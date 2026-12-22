using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace SmartPlaylist.Api
{
    [Authenticated]
    public class PlaylistLogService : IService, IRequiresRequest
    {
        private readonly ISessionContext _sessionContext;
        public IRequest Request { get; set; }

        public PlaylistLogService(ISessionContext sessionContext)
        {
            _sessionContext = sessionContext;
        }

        public async Task Get(LogFileRequest request)
        {
            if (request == null || !Guid.TryParse(request.Id, out var playlistId))
            {
                throw new ArgumentException("Invalid smart playlist identifier.");
            }

            var currentUser = GetUser();
            var isAdminOrApiKey = currentUser == null || (currentUser.Policy?.IsAdministrator ?? false);

            var dto = await Plugin.Instance.SmartPlaylistStore
                .GetSmartPlaylistAsync(playlistId)
                .ConfigureAwait(false);

            if (dto == null)
            {
                throw new ResourceNotFoundException("Log file not found.");
            }

            if (currentUser != null && !isAdminOrApiKey && dto.UserId != currentUser.Id)
            {
                throw new SecurityException("Access denied to another user's smart playlist log.");
            }

            string logPath;
            try
            {
                logPath = Plugin.Instance.SmartPlaylistStore.GetLogFilePath(dto.UserId, playlistId.ToString("D"));
            }
            catch (FileNotFoundException)
            {
                throw new ResourceNotFoundException("Log file not found.");
            }

            await Request.Response.TransmitFile(
                logPath,
                0,
                0,
                MediaBrowser.Model.IO.FileShareMode.Read,
                CancellationToken.None).ConfigureAwait(false);
        }

        private User GetUser()
        {
            return _sessionContext.GetUser(Request);
        }
    }
}
