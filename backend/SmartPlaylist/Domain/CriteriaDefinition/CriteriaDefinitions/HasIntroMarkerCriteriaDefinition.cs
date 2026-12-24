using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using SmartPlaylist.Domain.Rule;
using SmartPlaylist.Domain.Values;

namespace SmartPlaylist.Domain.CriteriaDefinition.CriteriaDefinitions
{
    public class HasIntroMarkerCriteriaDefinition : CriteriaDefinition
    {
        private static readonly PropertyInfo MarkerTypeProp = typeof(ChapterInfo).GetProperty("MarkerType", BindingFlags.Public | BindingFlags.Instance);
        private static readonly ConcurrentDictionary<Type, MethodInfo> GetChaptersMethodCache = new ConcurrentDictionary<Type, MethodInfo>();
        internal static Func<BaseItem, IEnumerable<ChapterInfo>> ChaptersProvider;

        public override string Name => "Has Intro Marker";

        public override CriteriaDefinitionType Type => BoolValueDefinitionType.Instance;

        public override Value GetValue(UserItem item)
        {
            if (item?.Item == null)
            {
                return BoolValue.Create(false);
            }

            IEnumerable<ChapterInfo> chapters = null;
            try
            {
                var provider = ChaptersProvider;
                if (provider != null)
                {
                    chapters = provider(item.Item);
                }
                else
                {
                    var repo = Plugin.Instance?.ItemRepository;
                    if (repo != null)
                    {
                        chapters = InvokeGetChaptersCompat(repo, item.Item);
                    }
                }
            }
            catch
            {
                chapters = null;
            }

            if (chapters == null)
            {
                return BoolValue.Create(false);
            }

            bool hasIntro = chapters.Any(IsIntroStartChapter);
            return BoolValue.Create(hasIntro);
        }

        internal static IEnumerable<ChapterInfo> InvokeGetChaptersCompat(object itemRepository, BaseItem item)
        {
            if (itemRepository == null || item == null)
            {
                return null;
            }

            var method = GetChaptersMethodCache.GetOrAdd(itemRepository.GetType(), FindGetChaptersMethod);
            if (method == null)
            {
                return null;
            }

            var parameters = method.GetParameters();
            var args = parameters.Length == 2
                ? new object[] { item, CancellationToken.None }
                : new object[] { item };
            return method.Invoke(itemRepository, args) as IEnumerable<ChapterInfo>;
        }

        private static MethodInfo FindGetChaptersMethod(Type repoType)
        {
            var candidates = repoType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => !m.IsGenericMethodDefinition && string.Equals(m.Name, "GetChapters", StringComparison.Ordinal))
                .ToArray();

            MethodInfo withToken = null;
            foreach (var m in candidates)
            {
                var p = m.GetParameters();
                if (p.Length == 1 && p[0].ParameterType.IsAssignableFrom(typeof(BaseItem)))
                {
                    return m;
                }
                if (p.Length == 2
                    && p[0].ParameterType.IsAssignableFrom(typeof(BaseItem))
                    && p[1].ParameterType == typeof(CancellationToken))
                {
                    withToken = m;
                }
            }

            return withToken;
        }

        private static bool IsIntroStartChapter(ChapterInfo chapter)
        {
            if (chapter == null || MarkerTypeProp == null)
            {
                return false;
            }

            try
            {
                var val = MarkerTypeProp.GetValue(chapter);
                return val != null && string.Equals(val.ToString(), "IntroStart", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}
