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
    internal static Func<VirtualFolderInfo[]> VirtualFoldersProvider;

    private static readonly ListValue[] _videoRanges = new[]
    {
        ListValue.Create("Dolby Vision"),
        ListValue.Create("HDR"),
        ListValue.Create("HDR10"),
        ListValue.Create("HDR10+"),
        ListValue.Create("HLG"),
        ListValue.Create("SDR")
    };

    private static readonly ListValue[] _spatialAudioFormats = new[]
    {
        ListValue.Create("Dolby Atmos"),
        ListValue.Create("DTS-HD HRA"),
        ListValue.Create("DTS-HD MA"),
        ListValue.Create("DTS:X"),
        ListValue.Create("FLAC"),
        ListValue.Create("PCM"),
        ListValue.Create("TrueHD")
    };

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

    public static ListValue[] VideoRanges => _videoRanges;

    public static ListValue[] SpatialAudioFormats => _spatialAudioFormats;

    public static ListValue[] Libraries => GetLibrariesForUser(null);

    public static ListValue[] GetLibrariesForUser(User user)
    {
        try
        {
            var provider = VirtualFoldersProvider;
            IEnumerable<VirtualFolderInfo> folders = provider != null
                ? (IEnumerable<VirtualFolderInfo>)provider()
                : Plugin.Instance?.LibraryManager?.GetVirtualFolders();
            if (folders == null)
            {
                return new[] { ListValue.Create("") };
            }

            IEnumerable<VirtualFolderInfo> visible = folders.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name));
            if (user != null && user.Policy != null && !user.Policy.IsAdministrator && !user.Policy.EnableAllFolders)
            {
                var enabled = new HashSet<string>(
                    (user.Policy.EnabledFolders ?? Array.Empty<string>())
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Select(NormalizeFolderId),
                    StringComparer.OrdinalIgnoreCase);

                visible = visible.Where(vf =>
                    (!string.IsNullOrWhiteSpace(vf.Guid) && enabled.Contains(NormalizeFolderId(vf.Guid)))
                    || (!string.IsNullOrWhiteSpace(vf.ItemId) && enabled.Contains(NormalizeFolderId(vf.ItemId))));
            }

            var list = visible
                .Select(x => x.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Select(x => ListValue.Create(x))
                .ToArray();

            return list.Length > 0 ? list : new[] { ListValue.Create("") };
        }
        catch (Exception ex)
        {
            Plugin.Instance?.Logger?.ErrorException("Error loading library list.", ex);
            return new[] { ListValue.Create("") };
        }
    }

    private static string NormalizeFolderId(string id)
    {
        return (id ?? string.Empty).Trim().Replace("-", string.Empty);
    }

    public static string[] GetItemLibraryNames(BaseItem item)
    {
        if (item == null)
        {
            return Array.Empty<string>();
        }

        var lm = Plugin.Instance?.LibraryManager;
        if (lm == null)
        {
            return Array.Empty<string>();
        }

        try
        {
            var folders = lm.GetCollectionFolders(item);
            if (folders != null && folders.Length > 0)
            {
                var names = folders
                    .Select(f => f?.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (names.Length > 0)
                {
                    return names;
                }
            }
        }
        catch
        {
            // Fallback to virtual folder location matching below.
        }

        try
        {
            var itemPath = item.Path ?? item.ContainingFolderPath;
            if (string.IsNullOrWhiteSpace(itemPath))
            {
                return Array.Empty<string>();
            }

            var normalizedItem = itemPath.Replace('\\', '/');
            var virtualFolders = lm.GetVirtualFolders();
            if (virtualFolders == null)
            {
                return Array.Empty<string>();
            }

            var matched = new List<string>();
            foreach (var vf in virtualFolders)
            {
                if (vf == null || string.IsNullOrWhiteSpace(vf.Name) || vf.Locations == null)
                {
                    continue;
                }

                foreach (var loc in vf.Locations)
                {
                    if (string.IsNullOrWhiteSpace(loc)) continue;
                    var normLoc = loc.Replace('\\', '/').TrimEnd('/') + "/";
                    if (normalizedItem.StartsWith(normLoc, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(normalizedItem.TrimEnd('/'), normLoc.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    {
                        matched.Add(vf.Name);
                        break;
                    }
                }
            }

            return matched.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
