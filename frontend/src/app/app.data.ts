import { AppData, AppPlaylist } from '~/app/types/appData';
import { demoAppData, demoAppPlaylistView, demoServerResponse } from '~/app/app.demo';
import { Playlist, PlaylistInfo, PlaylistPreview, DistributeRequest, DistributeResult, ServerResponse } from './types/playlist';

export const loadAppData = (appId: string): Promise<AppData> => {
    return new Promise<AppData>(res => {
        res({
            appId: appId,
            ...demoAppData,
        });
    });
};

export const saveAppPlaylist = (playlist: AppPlaylist, saveSortJob: boolean): Promise<ServerResponse<Playlist> | void> => {
    // tslint:disable-next-line:no-console
    return new Promise<ServerResponse<Playlist> | void>(res => {
        res();
    });
};

export const deletePlaylist = (playlistId: string, remove: boolean): Promise<void> => {
    return new Promise<void>(res => {
        res();
    });
};

export const viewPlaylist = (playlistId: string, execute: boolean): Promise<PlaylistInfo> => {
    return new Promise<PlaylistInfo>(res => {
        res({
            ...demoAppPlaylistView
        });
    });
};

export const viewPlaylistLog = (playlistId: string): Promise<string> => {
    return new Promise<string>(res => {
        res('');
    });
};

export const importPlaylists = (uploadFile: File): Promise<ServerResponse<string>> => {
    return new Promise<ServerResponse<string>>(res => {
        res({
            ...demoServerResponse
        })
    })
}

export const previewPlaylist = (playlist: AppPlaylist): Promise<ServerResponse<PlaylistPreview>> => {
    return new Promise<ServerResponse<PlaylistPreview>>(res => {
        res({
            success: true,
            response: {
                totalCandidates: 0,
                matchedBeforeGrouping: 0,
                finalCount: 0,
                durationMs: 0,
                items: [],
                ruleBreakdown: []
            }
        });
    });
};

export const distributePlaylist = (request: DistributeRequest): Promise<ServerResponse<DistributeResult>> => {
    return new Promise<ServerResponse<DistributeResult>>(res => {
        res({
            success: true,
            response: {
                createdCount: 0,
                updatedCount: 0,
                skippedCount: 0,
                targets: []
            }
        });
    });
};