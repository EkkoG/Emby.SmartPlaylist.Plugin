using System;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;
using SmartPlaylist.Contracts;

namespace SmartPlaylist.Api
{
    [Authenticated]
    [Route("/smartplaylist", "POST", Summary = "Save a smart playlist or collection")]
    public class SaveSmartPlaylist : SmartPlaylistDto, IReturn<ResponseDto<SmartPlaylistDto>>
    { }

    [Authenticated]
    [Route("/smartplaylist/sort", "POST", Summary = "Save smart playlist sort configuration")]
    public class SaveSortJobPlaylist : SmartPlaylistDto, IReturn<ResponseDto<SmartPlaylistDto>>
    { }

    [Authenticated]
    [Route("/smartplaylist/log/{Id}", "GET", Summary = "Download a smart playlist execution log")]
    public class LogFileRequest : IReturn
    {
        public string Id { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/{Id}/{Keep}", "DELETE", Summary = "Delete a smart playlist or collection")]
    public class DeleteSmartPlaylist : IReturnVoid
    {
        public string Id { get; set; }
        public bool Keep { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/appData", "GET", Summary = "Get Smart Playlist application data for the current user")]
    public class GetAppData : IReturn<AppDataResponse>
    { }

    [Authenticated]
    [Route("/smartplaylist/info/{Id}", "GET", Summary = "Get smart playlist metadata and items")]
    public class GetPlaylistItems : IReturn<SmartPlaylistInfoDto>
    {
        public string Id { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/info/{Id}", "POST", Summary = "Queue manual execution for a smart playlist")]
    public class ExecutePlaylist : IReturn<SmartPlaylistInfoDto>
    {
        public string Id { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/export/{payload}", "GET", Summary = "Export selected smart playlists as a zip archive")]
    public class ExportPlaylists : IReturn
    {
        public string payload { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/import", "POST", Summary = "Import smart playlists from a zip archive")]
    public class Import : IReturn<ResponseDto<string>>
    {
        public string type { get; set; }
        public string UploadFile { get; set; }
    }

    [Authenticated]
    [Route("/smartplaylist/explain_rules", "POST", Summary = "Explain smart playlist rules as a hierarchy")]
    public class ExplainPlaylistRules : SmartPlaylistDto, IReturn<ResponseDto<HierarchyStringDto>>
    { }

    [Authenticated]
    [Route("/smartplaylist/preview", "POST", Summary = "Dry-run preview a smart playlist without saving or mutating Emby")]
    public class PreviewSmartPlaylist : SmartPlaylistDto, IReturn<ResponseDto<SmartPlaylistPreviewDto>>
    { }

    [Authenticated]
    [Route("/smartplaylist/distribute", "POST", Summary = "Distribute or sync a smart playlist template to target users (admin only)")]
    public class DistributeSmartPlaylist : DistributePlaylistRequest, IReturn<ResponseDto<DistributePlaylistResultDto>>
    { }
}
