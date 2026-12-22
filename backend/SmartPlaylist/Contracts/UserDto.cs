using System;
using System.Linq;
using MediaBrowser.Controller.Entities;

namespace SmartPlaylist.Contracts
{
    [Serializable]
    public class UserDto
    {
        public string Id { get; set; }
        public string Name { get; set; }

        public static UserDto[] All => ForUser(null);

        public static UserDto[] ForUser(User currentUser)
        {
            if (currentUser != null && !(currentUser.Policy?.IsAdministrator ?? false))
            {
                return new[]
                {
                    new UserDto
                    {
                        Id = currentUser.Id.ToString(),
                        Name = currentUser.Name
                    }
                };
            }

            var userManager = Plugin.Instance?.UserManager;
            if (userManager == null)
            {
                return Array.Empty<UserDto>();
            }

            return userManager.GetUsers(new MediaBrowser.Model.Querying.UserQuery()).Items
                .Select(x => new UserDto
                {
                    Id = x.Id.ToString(),
                    Name = x.Name
                }).ToArray();
        }
    }
}
