import * as React from 'react';
import { Playlist, ServerResponse } from '~/app/types/playlist';
import { createPlaylist, duplicatePlaylist } from '~/app/types/playlist.factory';
import { AppAction, AppState } from '~/app/state/app.reducer';
import { AppData } from '~/app/types/appData';
import { saveAppPlaylist, deletePlaylist, viewPlaylist } from '~/app/app.data';
import { getAppEditPlaylist, getAppPlaylistForPlaylist, getAppSortJobPlaylist } from '~/app/state/app.selectors';
import { ConfirmDeletePlaylist, DeleteData } from '~/emby/components/Confirmation';
import { showError, showInfo } from '~/common/helpers/utils';


export type AppActions = {
    addNewPlaylist(): void;
    addPlaylistFromTemplate(playlist: Playlist): void;
    editPlaylist(plalist: Playlist): void;
    duplicatePlaylist(plalist: Playlist): void;
    editSortJob(plalist: Playlist): void;
    updatePlaylist(plalist: Playlist): void;
    savePlaylist(): void;
    saveSortJob(): void;
    deletePlaylist(plalist: Playlist, keep: boolean): void;
    discardPlaylist(): void;
    loadAppData(appData: AppData): void;
    viewPlaylist(plalist: Playlist): void;
    executePlaylist(plalist: Playlist): void;
    confirmDeletePlaylist(plalist: Playlist): void;
    reset(): void;
};

export function handleSaveResponse(response: ServerResponse<Playlist>, dis) {
    if (response && response.success) {
        dis({
            type: 'app:savePlaylist',
            playlist: response.response
        });
    } else {
        showError({ label: 'Error saving playlist', content: (response && response.error) || 'Unknown error', modal: false });
    }
}

export const createAppActions = (
    dispatcher: React.Dispatch<AppAction>,
    state: AppState,
): AppActions => {
    return {
        addNewPlaylist: () => {
            dispatcher({
                type: 'app:addNewPlaylist',
                playlist: createPlaylist(),
            });
        },
        addPlaylistFromTemplate: (playlist: Playlist) => {
            dispatcher({
                type: 'app:addNewPlaylist',
                playlist: playlist,
            });
        },
        editPlaylist: (playlist: Playlist) => {
            dispatcher({
                type: 'app:editPlaylist',
                playlist: playlist,
            });
        },
        duplicatePlaylist: (playlist: Playlist) => {
            dispatcher({
                type: 'app:addNewPlaylist',
                playlist: duplicatePlaylist(playlist),
            });
        },
        editSortJob: (playlist: Playlist) => {
            dispatcher({
                type: 'app:editSortJob',
                playlist: playlist,
            });
        },
        updatePlaylist: async (playlist: Playlist) => {
            try {
                const response = await saveAppPlaylist(getAppPlaylistForPlaylist(playlist), false);
                if (response && response.success) {
                    dispatcher({
                        type: 'app:updatePlaylist',
                        playlist: response.response || playlist
                    });
                } else {
                    showError({ label: 'Error updating playlist', content: (response && response.error) || 'Save rejected', modal: false });
                }
            } catch (err) {
                showError({ label: 'Error updating playlist', content: err, modal: false });
            }
        },
        savePlaylist: async () => {
            try {
                const response = (await saveAppPlaylist(getAppEditPlaylist(state), false)) as ServerResponse<Playlist>;
                handleSaveResponse(response, dispatcher);
            } catch (err) {
                showError({ label: 'Error saving playlist', content: err, modal: false });
            }
        },
        saveSortJob: async () => {
            try {
                const response = (await saveAppPlaylist(getAppSortJobPlaylist(state), true)) as ServerResponse<Playlist>;
                handleSaveResponse(response, dispatcher);
            } catch (err) {
                showError({ label: 'Error saving sort job', content: err, modal: false });
            }
        },
        deletePlaylist: async (plalist: Playlist, keep: boolean) => {
            try {
                await deletePlaylist(plalist.id, keep);
                dispatcher({
                    type: 'app:removePlaylist',
                    playlist: plalist,
                    keep: keep
                });
            } catch (err) {
                showError({ label: 'Error deleting playlist', content: err, modal: false });
            }
        },
        viewPlaylist: async (plalist: Playlist) => {
            try {
                dispatcher({
                    type: 'app:loadPlaylistInfo',
                    playlistInfo: await viewPlaylist(plalist.id, false)
                });
            } catch (err) {
                showError({ label: 'Error loading playlist details', content: err, modal: false });
            }
        },
        executePlaylist: async (plalist: Playlist) => {
            try {
                showInfo('Executing playlist: ' + plalist.name, false);
                await viewPlaylist(plalist.id, true);
            } catch (err) {
                showError({ label: 'Error executing playlist', content: err, modal: false });
            }
        },
        discardPlaylist: () => {
            dispatcher({
                type: 'app:discardPlaylist',
            });
        },
        confirmDeletePlaylist: (plalist: Playlist) => {
            dispatcher({
                type: 'app:confirmDeletePlaylist',
                confirmationProps: {
                    title: 'Confirm playlist removal',
                    data: { playlist: plalist, keep: false } as DeleteData,
                    question: `Are you sure you want to delete the playlist: "${plalist.name}" ?`,
                    control: ConfirmDeletePlaylist,
                    onNo: () => { },
                    onYes: (data => {
                        deletePlaylist(data.playlist.id, data.keep)
                            .then(() => {
                                dispatcher({
                                    type: 'app:removePlaylist',
                                    playlist: data.playlist,
                                    keep: data.keep
                                });
                            })
                            .catch(err => {
                                dispatcher({ type: 'app:discardPlaylist' });
                                showError({ label: 'Error deleting playlist', content: err, modal: false });
                            });
                    })
                }
            });
        },
        loadAppData: (appData: AppData) => {
            dispatcher({
                type: 'app:loadSettings',
                settings: appData,
            });
        },
        reset: () => {
            dispatcher({
                type: 'app:reset'
            });
        }
    };
};
