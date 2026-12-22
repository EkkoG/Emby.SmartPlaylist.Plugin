using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using SmartPlaylist.Comparers;

namespace SmartPlaylist.Domain
{
    public class UserFolder
    {
        private const int FolderExpandBatchSize = 500;

        public UserFolder(User user, SmartPlaylist smartPlaylist)
        {
            User = user;
            SmartPlaylist = smartPlaylist;
        }

        public User User { get; }
        public SmartPlaylist SmartPlaylist { get; }


        public virtual BaseItem[] GetItems()
        {
            return Array.Empty<BaseItem>();
        }

        public virtual BaseItem[] GetSourceItems()
        {
            return ExpandFolders(GetItems(), User);
        }

        public static BaseItem[] ExpandFolders(IEnumerable<BaseItem> items, User user)
        {
            if (items == null)
            {
                return Array.Empty<BaseItem>();
            }

            var nonFolders = new List<BaseItem>();
            var folderIdSet = new HashSet<long>();
            foreach (var item in items)
            {
                if (item == null)
                {
                    continue;
                }

                if (item is Folder folder)
                {
                    if (folder.InternalId > 0)
                    {
                        folderIdSet.Add(folder.InternalId);
                    }
                }
                else
                {
                    nonFolders.Add(item);
                }
            }

            if (folderIdSet.Count == 0)
            {
                return nonFolders
                    .Distinct(new BaseItemEqualByInternalId())
                    .ToArray();
            }

            var folderIds = folderIdSet.ToArray();
            var results = new List<BaseItem>(nonFolders);
            if (BaseItem.LibraryManager != null)
            {
                for (int offset = 0; offset < folderIds.Length; offset += FolderExpandBatchSize)
                {
                    var batch = folderIds.Skip(offset).Take(FolderExpandBatchSize).ToArray();
                    var expanded = BaseItem.LibraryManager.GetItemsResult(new InternalItemsQuery(user)
                    {
                        AncestorIds = batch,
                        Recursive = true,
                        IsVirtualItem = false,
                        IncludeItemTypes = Const.SupportedItemTypeNames,
                        DtoOptions = new DtoOptions(true)
                        {
                            EnableImages = false
                        }
                    })?.Items;

                    if (expanded != null)
                    {
                        results.AddRange(expanded);
                    }
                }
            }

            return results
                .Where(x => x != null)
                .Distinct(new BaseItemEqualByInternalId())
                .ToArray();
        }
    }
}