import * as React from 'react';
import { AppContext } from '~/app/state/app.context';
import './PlaylistList.css';
import { ListItem } from '~/common/components/ListItem';
import { Playlist } from '../types/playlist';
import { showError } from '~/common/helpers/utils';

type PlaylistListProps = {
    onDistributeClick?(playlist: Playlist): void;
};

export const PlaylistList: React.FC<PlaylistListProps> = props => {
    const appContext = React.useContext(AppContext);

    const { getPlaylists, editPlaylist, updatePlaylist, confirmDeletePlaylist, viewPlaylist, executePlaylist, editSortJob, duplicatePlaylist, isAdmin } = appContext;
    const admin = isAdmin ? isAdmin() : false;

    return (
        <>
            {getPlaylists().map(playlist => {
                const canDistribute = admin
                    && playlist.smartType === 'Playlist'
                    && playlist.sourceType !== 'Smart Playlist (Execute)'
                    && playlist.sourceType !== 'Playlist';
                return (
                <ListItem
                    key={playlist.id}
                    onDeleteClick={() => confirmDeletePlaylist(playlist)}
                    onEditClick={() => editPlaylist(playlist)}
                    onDuplicateClick={() => duplicatePlaylist(playlist)}
                    onDistributeClick={() => props.onDistributeClick && props.onDistributeClick(playlist)}
                    canDistribute={canDistribute}
                    onViewClick={() => viewPlaylist(playlist)}
                    onExecuteClick={() => executePlaylist(playlist)}
                    onSortJobClick={() => editSortJob(playlist)}
                    onOpenClick={() => {
                        if (!playlist.internalId || playlist.internalId <= 0) {
                            showError({ label: 'Cannot open playlist', content: 'Playlist has not been created in Emby yet.', modal: false });
                            return;
                        }
                        const url = `index.html#!/item?id=${encodeURIComponent(String(playlist.internalId))}&serverId=${encodeURIComponent(window.ApiClient.serverId())}`;
                        window.open(url, '_blank', 'noopener,noreferrer');
                    }}
                    onUpdateDataClick={(pl: Partial<Playlist>) => {
                        updatePlaylist({
                            ...playlist,
                            ...pl
                        });
                    }}
                    playList={playlist}
                />
                );
            })}
        </>
    );
};
