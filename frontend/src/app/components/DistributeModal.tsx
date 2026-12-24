import * as React from 'react';
import { Modal } from '~/emby/components/Modal';
import { Toggle } from '~/common/components/Toggle';
import { Input } from '~/common/components/Input';
import { DistributeResult, Playlist } from '~/app/types/playlist';
import { User } from '~/app/types/appData';
import { distributePlaylist } from '~/app/app.data';
import { showError, showInfo } from '~/common/helpers/utils';

export type DistributeModalProps = {
    playlist: Playlist;
    users: User[];
    onClose(): void;
    onCompleted?(result: DistributeResult): void;
};

const normalizeId = (id?: string) => (id || '').replace(/-/g, '').toLowerCase();

export const DistributeModal: React.FC<DistributeModalProps> = props => {
    const [selectedIds, setSelectedIds] = React.useState<string[]>([]);
    const [nameTemplate, setNameTemplate] = React.useState<string>('{Name}');
    const [executeImmediately, setExecuteImmediately] = React.useState<boolean>(true);
    const [submitting, setSubmitting] = React.useState<boolean>(false);

    const eligibleUsers = React.useMemo(() => {
        const ownerId = normalizeId(props.playlist.userId);
        if (!ownerId) return props.users;
        return props.users.filter(u => normalizeId(u.id) !== ownerId);
    }, [props.users, props.playlist.userId]);

    const toggleUser = (uid: string, checked: boolean) => {
        if (checked && !selectedIds.includes(uid)) {
            setSelectedIds(prev => [...prev, uid]);
        } else if (!checked && selectedIds.includes(uid)) {
            setSelectedIds(prev => prev.filter(x => x !== uid));
        }
    };

    const handleConfirm = async () => {
        if (submitting || selectedIds.length === 0) return;
        setSubmitting(true);
        try {
            const resp = await distributePlaylist({
                sourcePlaylistId: props.playlist.id,
                targetUserIds: selectedIds,
                nameTemplate: nameTemplate.trim() || '{Name}',
                executeImmediately,
            });
            if (resp && resp.success && resp.response) {
                const r = resp.response;
                showInfo(
                    `Distributed "${props.playlist.name}": created ${r.createdCount}, updated ${r.updatedCount}, skipped ${r.skippedCount}.`,
                    false
                );
                if (props.onCompleted) {
                    props.onCompleted(r);
                }
                props.onClose();
            } else {
                showError({
                    label: 'Distribute failed',
                    content: (resp && resp.error) || 'Unknown error',
                    modal: false,
                });
            }
        } catch (err) {
            showError({ label: 'Distribute failed', content: err, modal: false });
        } finally {
            setSubmitting(false);
        }
    };

    return (
        <Modal
            title={`Distribute "${props.playlist.name}" to Users`}
            confirmLabel={submitting ? 'Distributing...' : 'Distribute / Sync'}
            confirmDisable={submitting || selectedIds.length === 0 || eligibleUsers.length === 0}
            onClose={() => props.onClose()}
            onConfirm={handleConfirm}
            small={true}
        >
            <div style={{ paddingTop: '12px', paddingBottom: '8px', opacity: 0.85 }}>
                Creates or syncs an independent per-user copy of this playlist for each selected user. User-specific rules (Played, Favorite, etc.) are automatically bound to each target user.
            </div>
            <Input
                label="Playlist name template ({Name}, {User}):"
                value={nameTemplate}
                maxWidth={true}
                onChange={e => setNameTemplate(e.target.value)}
                onBlur={e => setNameTemplate(e.target.value)}
            />
            <div style={{ margin: '8px 0' }}>
                <Toggle
                    id="toggle-distribute-exec"
                    label="Execute distributed playlists immediately"
                    labelPos="right"
                    checked={executeImmediately}
                    onToggled={v => setExecuteImmediately(v)}
                />
            </div>
            <div style={{ marginTop: '10px', fontWeight: 600 }}>Target Users:</div>
            {eligibleUsers.length === 0 ? (
                <div style={{ opacity: 0.75, padding: '8px 0' }}>
                    No other Emby users are available to distribute this playlist to.
                </div>
            ) : (
                <ul style={{ listStyle: 'none', paddingLeft: 0, maxHeight: '260px', overflowY: 'auto' }}>
                    {eligibleUsers.map(u => (
                        <li key={u.id} style={{ padding: '4px 0' }}>
                            <Toggle
                                id={`dist-user-${u.id}`}
                                checked={selectedIds.includes(u.id)}
                                label={u.name}
                                labelPos="right"
                                onToggled={val => toggleUser(u.id, val)}
                            />
                        </li>
                    ))}
                </ul>
            )}
        </Modal>
    );
};
