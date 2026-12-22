using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using SmartPlaylist;
using SmartPlaylist.Domain.Values;

public static class Getter
{
    public enum FavoriteLikedEnum
    {
        Favorite,
        Liked,
        None
    }

    private static readonly object _cacheLock = new object();
    private static ListValue[] _officialRatings;
    private static ListValue[] _genre;
    private static Value[] _supportedTypes;
    private static ListValue[] _audioCodecs;
    private static ListValue[] _audioLanguages;
    private static ListValue[] _subtitleLanguages;
    private static ListValue[] _videoCodecs;

    private static readonly Dictionary<FavoriteLikedEnum, ListValue> _favLikedNon = new Dictionary<FavoriteLikedEnum, ListValue>
    {
        { FavoriteLikedEnum.Favorite, ListValue.Create("Favorite") },
        { FavoriteLikedEnum.Liked, ListValue.Create("Liked") },
        { FavoriteLikedEnum.None, ListValue.Create("None") }
    };

    public static Dictionary<FavoriteLikedEnum, ListValue> FavoriteLiked => _favLikedNon;

    /// <summary>
    /// Invokes ILibraryManager string-query methods compatibly across Emby 4.8 (without CancellationToken)
    /// and Emby 4.9/4.10+ (with trailing CancellationToken).
    /// </summary>
    internal static string[] QueryLibraryStrings(object libraryManager, string methodName, params object[] baseArgs)
    {
        if (libraryManager == null || string.IsNullOrEmpty(methodName))
        {
            return Array.Empty<string>();
        }

        var args = baseArgs ?? Array.Empty<object>();
        var targetType = libraryManager.GetType();
        var method = FindCompatibleMethod(targetType, methodName, args, withCancellationToken: false)
                     ?? FindCompatibleMethod(targetType, methodName, args, withCancellationToken: true)
                     ?? FindCompatibleMethod(typeof(ILibraryManager), methodName, args, withCancellationToken: false)
                     ?? FindCompatibleMethod(typeof(ILibraryManager), methodName, args, withCancellationToken: true);

        if (method == null)
        {
            return Array.Empty<string>();
        }

        var parameters = method.GetParameters();
        var invokeArgs = new object[parameters.Length];
        Array.Copy(args, invokeArgs, args.Length);
        if (parameters.Length == args.Length + 1 && parameters[args.Length].ParameterType == typeof(CancellationToken))
        {
            invokeArgs[args.Length] = CancellationToken.None;
        }

        try
        {
            var result = method.Invoke(libraryManager, invokeArgs);
            if (result is QueryResult<string> typedResult && typedResult.Items != null)
            {
                return typedResult.Items
                    .Where(x => !string.IsNullOrEmpty(x))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
        catch (TargetInvocationException ex)
        {
            Plugin.Instance?.Logger?.ErrorException($"Error invoking ILibraryManager.{methodName}.", ex.InnerException ?? ex);
        }
        catch (Exception ex)
        {
            Plugin.Instance?.Logger?.ErrorException($"Error invoking ILibraryManager.{methodName}.", ex);
        }

        return Array.Empty<string>();
    }

    private static MethodInfo FindCompatibleMethod(Type type, string methodName, object[] args, bool withCancellationToken)
    {
        int expectedLength = args.Length + (withCancellationToken ? 1 : 0);
        foreach (var candidate in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (candidate.IsGenericMethodDefinition || !string.Equals(candidate.Name, methodName, StringComparison.Ordinal))
            {
                continue;
            }

            ParameterInfo[] parameters;
            try
            {
                parameters = candidate.GetParameters();
            }
            catch
            {
                continue;
            }

            if (parameters.Length != expectedLength)
            {
                continue;
            }

            bool match = true;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] != null && !parameters[i].ParameterType.IsInstanceOfType(args[i]))
                {
                    match = false;
                    break;
                }
            }

            if (!match)
            {
                continue;
            }

            if (withCancellationToken && parameters[args.Length].ParameterType != typeof(CancellationToken))
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

    private static ListValue[] GetOrLoadCached(ref ListValue[] cacheField, Func<ILibraryManager, ListValue[]> loader, string defaultValue = "")
    {
        var current = Volatile.Read(ref cacheField);
        if (current != null)
        {
            return current;
        }

        var libraryManager = Plugin.Instance?.LibraryManager;
        if (libraryManager == null)
        {
            // Do not cache empty fallback when LibraryManager is not initialized yet.
            return new[] { ListValue.Create(defaultValue) };
        }

        lock (_cacheLock)
        {
            current = Volatile.Read(ref cacheField);
            if (current != null)
            {
                return current;
            }

            var loaded = loader(libraryManager);
            if (loaded != null && loaded.Length > 0)
            {
                Volatile.Write(ref cacheField, loaded);
                return loaded;
            }

            // Do not permanently cache an empty fallback on an empty or initializing library.
            return new[] { ListValue.Create(defaultValue) };
        }
    }

    public static ListValue[] Genres => GetOrLoadCached(
        ref _genre,
        lm =>
        {
            var genreItems = lm.GetGenres(new InternalItemsQuery())?.Items;
            if (genreItems == null) return Array.Empty<ListValue>();
            return genreItems
                .Select(x => x?.Item1?.ToString())
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct()
                .OrderBy(x => x)
                .Select(x => ListValue.Create(x))
                .ToArray();
        },
        "None");

    public static ListValue[] OfficialRatings => GetOrLoadCached(
        ref _officialRatings,
        lm =>
        {
            try
            {
                QueryResult<BaseItem> result = lm.QueryItems(new InternalItemsQuery
                {
                    HasOfficialRating = true,
                    DtoOptions = new MediaBrowser.Controller.Dto.DtoOptions(true)
                    {
                        EnableImages = false
                    }
                });

                return (result?.Items ?? Array.Empty<BaseItem>())
                    .Select(x => x?.OfficialRating)
                    .Where(x => !string.IsNullOrEmpty(x))
                    .Distinct()
                    .OrderBy(x => x)
                    .Select(x => ListValue.Create(x))
                    .ToArray();
            }
            catch (Exception ex)
            {
                Plugin.Instance?.Logger?.ErrorException("Error loading official ratings.", ex);
                return Array.Empty<ListValue>();
            }
        });

    public static Value[] SupportedTypes
    {
        get
        {
            var current = Volatile.Read(ref _supportedTypes);
            if (current == null)
            {
                lock (_cacheLock)
                {
                    current = Volatile.Read(ref _supportedTypes);
                    if (current == null)
                    {
                        current = Const.SupportedItemTypes
                            .OrderBy(x => x.MediaType.Name)
                            .Select(s => ListMapValue.Create(s.Description, s.MediaType.Name))
                            .Cast<Value>()
                            .ToArray();
                        Volatile.Write(ref _supportedTypes, current);
                    }
                }
            }
            return current;
        }
    }

    public static ListValue[] AudioCodecs => GetOrLoadCached(
        ref _audioCodecs,
        lm => QueryLibraryStrings(lm, "GetAudioCodecs", new InternalItemsQuery())
            .Select(x => ListValue.Create(x))
            .ToArray());

    public static ListValue[] AudioLanguages => GetOrLoadCached(
        ref _audioLanguages,
        lm => QueryLibraryStrings(lm, "GetStreamLanguages", new InternalItemsQuery(), MediaStreamType.Audio)
            .Select(x => ListValue.Create(x))
            .ToArray());

    public static ListValue[] SubtitleLanguages => GetOrLoadCached(
        ref _subtitleLanguages,
        lm => QueryLibraryStrings(lm, "GetStreamLanguages", new InternalItemsQuery(), MediaStreamType.Subtitle)
            .Select(x => ListValue.Create(x))
            .ToArray());

    public static ListValue[] VideoCodecs => GetOrLoadCached(
        ref _videoCodecs,
        lm => QueryLibraryStrings(lm, "GetVideoCodecs", new InternalItemsQuery())
            .Select(x => ListValue.Create(x))
            .ToArray());
}
