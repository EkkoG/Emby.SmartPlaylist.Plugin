import * as React from 'react';
import { Button } from '~/common/components/Button';
import { Icon } from '~/common/components/Icon';
import { InfoRow } from "~/common/components/InfoRow";
import { Inline } from "~/common/components/Inline";
import { Select } from "~/common/components/Select";
import { Toggle } from "~/common/components/Toggle";
import { UpdateTypes } from "../app.const";
import { AppContext } from "../state/app.context";
import { PlaylistContext } from "../state/playlist/playlist.context";
import './SortJobEditor.css';

type SortJobEditorProps = {};

export const SortJobEditor: React.FC<SortJobEditorProps> = () => {
    const playlistContext = React.useContext(PlaylistContext);
    const appContext = React.useContext(AppContext);
    const { updateBasicData } = playlistContext;
    const basicData = playlistContext.getBasicData();
    const OrdersBy = appContext.getOrdersBy();
    const currentThenBys = basicData.sortJob.thenBys || [];

    return (
        <>
            <Inline>
                <Toggle
                    id="Sort-Enabled"
                    label='Enabled:'
                    checked={basicData.sortJob.enabled}
                    onToggled={c => {
                        updateBasicData({
                            sortJob: {
                                ...basicData.sortJob,
                                enabled: c
                            }
                        });
                    }} />
                <Select
                    label='Sort by:'
                    disabled={!basicData.sortJob.enabled}
                    maxWidth={true}
                    values={OrdersBy}
                    value={basicData.sortJob.orderBy}
                    onChange={newVal => {
                        const thenBys = currentThenBys.filter(x => x !== newVal);
                        updateBasicData({
                            sortJob: {
                                ...basicData.sortJob,
                                orderBy: newVal,
                                thenBys: thenBys
                            },
                        });
                    }}
                />
                <Select
                    label="Sort Trigger:"
                    disabled={!basicData.sortJob.enabled}
                    values={UpdateTypes.filter(x => x === 'Daily' || x === 'Weekly' || x === 'Monthly')}
                    value={basicData.sortJob.updateType}
                    onChange={newVal =>
                        updateBasicData({
                            sortJob: {
                                ...basicData.sortJob,
                                updateType: newVal
                            }
                        })
                    }
                    style={{ width: '120px' }}
                />
            </Inline>
            {basicData.sortJob.enabled && (
                <>
                    <Inline>
                        Then by:
                    </Inline>
                    <div className='thenby-container'>
                        <div className='thenby-container'>
                            {currentThenBys.map((thenBy, i) => (
                                <div className='thenby-container' key={`thenBy_row_${i}_${thenBy}`}>
                                    <Select
                                        value={thenBy}
                                        values={OrdersBy.filter(order => order === thenBy ||
                                            !(basicData.sortJob.orderBy === order || currentThenBys.includes(order)))}
                                        onChange={newVal => {
                                            const nextThenBys = currentThenBys.map((val, idx) => idx === i ? newVal : val);
                                            updateBasicData({
                                                sortJob: {
                                                    ...basicData.sortJob,
                                                    thenBys: nextThenBys
                                                }
                                            });
                                        }}
                                    />
                                    <Button onClick={() => {
                                        const nextThenBys = currentThenBys.filter((_, idx) => idx !== i);
                                        updateBasicData({
                                            sortJob: {
                                                ...basicData.sortJob,
                                                thenBys: nextThenBys
                                            }
                                        });
                                    }}>
                                        <Icon type="remove" />
                                    </Button>
                                </div>
                            ))}
                        </div>
                        <div className='thenby-container'>
                            <Button onClick={() => {
                                const nextOrder = OrdersBy.find(
                                    x => x !== basicData.sortJob.orderBy && !currentThenBys.includes(x)
                                );
                                if (!nextOrder) {
                                    return;
                                }
                                updateBasicData({
                                    sortJob: {
                                        ...basicData.sortJob,
                                        thenBys: [...currentThenBys, nextOrder]
                                    }
                                });
                            }}>
                                <Icon type="add" />
                            </Button>
                        </div>
                    </div>
                </>
            )}
            {basicData.sortJob.enabled && (
                <>
                    <InfoRow InfoItems={[
                        { label: 'Last Run Duration: ', text: basicData.sortJob.lastDurationStr ? basicData.sortJob.lastDurationStr : 'N/A', visible: true },
                        { label: 'Runs: ', text: basicData.sortJob.syncCount ? basicData.sortJob.syncCount.toString() : 'N/A', visible: true },
                        { label: 'Last Updated: ', text: basicData.sortJob.lastUpdated ? basicData.sortJob.lastUpdated.toLocaleString() : 'N/A', visible: true }
                    ]} />
                    <InfoRow InfoItems={[
                        { label: 'Last Ran: ', text: basicData.sortJob.lastRan ? basicData.sortJob.lastRan.toLocaleString() : 'N/A', visible: true },
                        { label: 'Next Run: ', text: basicData.sortJob.nextUpdate ? basicData.sortJob.nextUpdate.toLocaleString() : 'N/A', visible: true }
                    ]} />
                    <InfoRow InfoItems={[
                        { label: 'Status: ', text: basicData.sortJob.status ? basicData.sortJob.status : 'N/A', visible: true }
                    ]} />
                </>
            )}
        </>
    );
};
