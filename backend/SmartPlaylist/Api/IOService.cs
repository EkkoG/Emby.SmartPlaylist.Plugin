using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using SmartPlaylist.Contracts;
using SmartPlaylist.Infrastructure;
using SmartPlaylist.Services.SmartPlaylist;

namespace SmartPlaylist.Api
{
    [Authenticated]
    public class IOService : IService, IRequiresRequest
    {
        private readonly ISmartPlaylistStore _smartPlaylistStore;
        private readonly ISessionContext _sessionContext;
        public IRequest Request { get; set; }

        public IOService(ISessionContext sessionContext)
        {
            _sessionContext = sessionContext;
            _smartPlaylistStore = Plugin.Instance.SmartPlaylistStore;
        }

        public async Task Get(ExportPlaylists request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.payload))
            {
                throw new ArgumentException("Export payload is required.");
            }

            string tempFile = string.Empty;
            try
            {
                byte[] decodedBytes = DecodeBase64Flexible(request.payload);
                var requestedIds = Encoding.UTF8.GetString(decodedBytes)
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim())
                    .Where(s => Guid.TryParse(s, out _))
                    .Select(s => Guid.Parse(s))
                    .Distinct()
                    .ToArray();

                var currentUser = GetUser();
                var isAdminOrApiKey = currentUser == null || (currentUser.Policy?.IsAdministrator ?? false);
                var allowedEntries = new List<(Guid UserId, string Id)>();
                foreach (var id in requestedIds)
                {
                    var dto = await _smartPlaylistStore.GetSmartPlaylistAsync(id).ConfigureAwait(false);
                    if (dto == null)
                    {
                        continue;
                    }
                    if (!isAdminOrApiKey && dto.UserId != currentUser.Id)
                    {
                        throw new SecurityException("Access denied exporting another user's smart playlist.");
                    }
                    allowedEntries.Add((dto.UserId, id.ToString("D")));
                }

                tempFile = await _smartPlaylistStore.ExportAsync(allowedEntries).ConfigureAwait(false);

                Request.Response.AddHeader("Content-Disposition", "attachment; filename=\"" + Path.GetFileName(tempFile) + "\"");
                await Request.Response.TransmitFile(
                    tempFile,
                    0,
                    0,
                    MediaBrowser.Model.IO.FileShareMode.Read,
                    CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempFile))
                    _smartPlaylistStore.Delete(tempFile);
            }
        }

        public async Task<object> Post(Import import)
        {
            try
            {
                if (import == null)
                {
                    return ResponseDto<string>.CreateError("Import payload is missing.");
                }

                var user = GetUser();
                if (user == null)
                {
                    throw new SecurityException("Authenticated user session is required to import playlists.");
                }

                if (string.Equals(import.type, "import", StringComparison.OrdinalIgnoreCase))
                {
                    DataUrl data = new DataUrl(import.UploadFile);
                    if (!IsSupportedZipUpload(data.ContentType, data.FileData))
                        throw new Exception("Invalid uploaded file, expected a zip archive.");

                    var allowCollections = user.Policy?.IsAdministrator ?? false;
                    var res = await _smartPlaylistStore.ImportAsync(data.FileData, user.Id, allowCollections).ConfigureAwait(false);

                    return ResponseDto<string>.CreateSuccess(res);
                }

                return ResponseDto<string>.CreateSuccess("Uploaded successfully");
            }
            catch (SecurityException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Plugin.Instance.Logger.ErrorException("Error importing smart playlists.", ex);
                return ResponseDto<string>.CreateError(ex.Message);
            }
        }

        private static bool IsSupportedZipUpload(string contentType, byte[] data)
        {
            if (data == null || data.Length < 4)
            {
                return false;
            }

            // Require ZIP magic header (PK\x03\x04 local header or PK\x05\x06 empty archive).
            bool hasZipMagic = data[0] == 0x50 && data[1] == 0x4B
                && ((data[2] == 0x03 && data[3] == 0x04) || (data[2] == 0x05 && data[3] == 0x06));
            if (!hasZipMagic)
            {
                return false;
            }

            return string.Equals(contentType, "application/zip", StringComparison.OrdinalIgnoreCase)
                || string.Equals(contentType, "application/x-zip-compressed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(contentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);
        }

        private static byte[] DecodeBase64Flexible(string payload)
        {
            try
            {
                string normalized = payload.Replace('-', '+').Replace('_', '/');
                int mod = normalized.Length % 4;
                if (mod > 0)
                {
                    normalized = normalized.PadRight(normalized.Length + (4 - mod), '=');
                }
                return Convert.FromBase64String(normalized);
            }
            catch (FormatException ex)
            {
                throw new ArgumentException("Malformed export payload.", nameof(payload), ex);
            }
        }

        private User GetUser()
        {
            return _sessionContext.GetUser(Request);
        }
    }
}
