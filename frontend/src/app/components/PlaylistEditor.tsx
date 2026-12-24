import * as React from 'react';
import { PlaylistContext } from '~/app/state/playlist/playlist.context';
import { Select } from '~/common/components/Select';
import { TreeView } from '~/common/components/TreeView/TreeView';
import { RuleTreeNodeContent } from '~/app/components/RuleTreeNodeContent';
import { Input } from '~/common/components/Input';
import { AppContext } from '~/app/state/app.context';
import { defaultGroupMatchType, defaultGroupOptions, GroupByModes, RuleMatchTypes, SmartTypes, UpdateTypes, CollectionModes, SourceTypes } from '~/app/app.const';
import { Inline } from '~/common/components/Inline';
import { TreeNodeData } from '~/common/components/TreeView/types/tree';
import { RuleOrRuleGroup } from '~/app/types/rule';
import { GroupByMode, PlaylistPreview } from '~/app/types/playlist';
import { AutoSize } from '~/common/components/AutoSize';
import { Toggle } from '~/common/components/Toggle';
import { Button } from '~/common/components/Button';
import { previewPlaylist } from '~/app/app.data';
import { getAppPlaylistForPlaylist } from '~/app/state/app.selectors';
import Collapsible from 'react-collapsible';
import './PlaylistEditor.css'
import { TextArea } from '~/emby/components/TextArea';
import { showError } from '~/common/helpers/utils';
type PlaylistEditorProps = {};


export const PlaylistEditor: React.FC<PlaylistEditorProps> = () => {
    const playlistContext = React.useContext(PlaylistContext);
    const appContext = React.useContext(AppContext);
    const { updateBasicData, changeExpand, isShuffleUpdateType } = playlistContext;
    const rulesTree = playlistContext.getRulesTree();
    const basicData = playlistContext.getBasicData();
    const ordersBy = appContext.getOrdersBy();
    var sourceItems = appContext.getSourcesFor(basicData.sourceType);
    const groupOptions = basicData.groupOptions || defaultGroupOptions;

    const [previewLoading, setPreviewLoading] = React.useState<boolean>(false);
    const [previewResult, setPreviewResult] = React.useState<PlaylistPreview | null>(null);
    const [previewError, setPreviewError] = React.useState<string>('');
    const mountedRef = React.useRef<boolean>(true);
    const previewReqIdRef = React.useRef<number>(0);

    React.useEffect(() => {
        mountedRef.current = true;
        return () => {
            mountedRef.current = false;
        };
    }, []);

    const previewDepsKey = React.useMemo(
        () => JSON.stringify({
            id: basicData.id,
            smartType: basicData.smartType,
            collectionMode: basicData.collectionMode,
            sourceType: basicData.sourceType,
            sourceId: basicData.source?.id || '',
            updateType: basicData.updateType,
            limit: basicData.limit,
            newItemOrder: basicData.newItemOrder,
            groupOptions: basicData.groupOptions,
            rulesTree,
        }),
        [
            basicData.id,
            basicData.smartType,
            basicData.collectionMode,
            basicData.sourceType,
            basicData.source?.id,
            basicData.updateType,
            basicData.limit,
            basicData.newItemOrder,
            basicData.groupOptions,
            rulesTree,
        ],
    );

    // Invalidate stale preview results whenever playlist matching/sorting/grouping rules change.
    React.useEffect(() => {
        previewReqIdRef.current += 1;
        setPreviewResult(null);
        setPreviewError('');
        setPreviewLoading(false);
    }, [previewDepsKey]);

    const runPreview = async () => {
        const edited = appContext.getEditedPlaylist();
        if (!edited || previewLoading) return;
        const reqId = ++previewReqIdRef.current;
        setPreviewLoading(true);
        setPreviewError('');
        try {
            const resp = await previewPlaylist(getAppPlaylistForPlaylist(edited));
            if (!mountedRef.current || reqId !== previewReqIdRef.current) return;
            if (resp && resp.success && resp.response) {
                setPreviewResult(resp.response);
            } else {
                setPreviewResult(null);
                setPreviewError((resp && resp.error) || 'Preview failed');
            }
        } catch (err) {
            if (!mountedRef.current || reqId !== previewReqIdRef.current) return;
            setPreviewResult(null);
            setPreviewError(err instanceof Error ? err.message : String(err));
        } finally {
            if (mountedRef.current && reqId === previewReqIdRef.current) {
                setPreviewLoading(false);
            }
        }
    };

    return (
        <>
            <Collapsible
                trigger="Setup"
                open={basicData.uiSections.setup}
                openedClassName='Window_look'
                contentOuterClassName={basicData.uiSections.setup ? '' : 'Hide_window'}
                onTriggerOpening={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        setup: true
                    },
                })
                }
                onTriggerClosing={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        setup: false
                    },
                })
                }

            >
                <Inline>
                    <Select
                        label="Type:"
                        values={SmartTypes.map(x => x)}
                        value={basicData.smartType}
                        onChange={newVal => {
                            updateBasicData({
                                smartType: newVal
                            })
                        }}
                        style={{ width: '120px' }}
                    />
                    {basicData.smartType === "Collection" && <Select
                        label='EpiMode:'
                        values={CollectionModes.map(x => x)}
                        value={basicData.collectionMode}
                        onChange={newVal =>
                            updateBasicData({
                                collectionMode: newVal
                            })
                        }
                        style={{ width: '100px' }}
                    />}
                    <Select
                        label='Source Type'
                        values={SourceTypes.map(x => x)}
                        value={basicData.sourceType}
                        onChange={newVal => {
                            const nextSources = appContext.getSourcesFor(newVal);
                            updateBasicData({
                                sourceType: newVal,
                                source: nextSources.length > 0 ? nextSources[0] : undefined,
                                monitorMode: false
                            });
                        }}
                        style={{ width: '150px' }}
                    />
                    {basicData.sourceType !== SourceTypes[0] && (
                        sourceItems.length > 0 ? (
                            <Select
                                label='Source'
                                values={sourceItems.map(x => x.name)}
                                value={(basicData.source && basicData.source.name) || sourceItems[0].name}
                                onChange={newVal => updateBasicData({
                                    source: sourceItems.find(x => x.name === newVal) || sourceItems[0]
                                })}
                            />
                        ) : (
                            <Select
                                label='Source'
                                disabled={true}
                                values={['(No sources available)']}
                                value='(No sources available)'
                                onChange={() => {}}
                            />
                        )
                    )}
                    <Input
                        maxWidth={true}
                        value={basicData.name}
                        label="Name:"
                        onBlur={e =>
                            updateBasicData({
                                name: e.target.value,
                            })
                        }
                    />
                    <Select
                        label="Update type:"
                        values={UpdateTypes.map(x => x)}
                        value={basicData.updateType}
                        onChange={newVal => {
                            const nextIsShuffle = newVal.indexOf('Shuffle') !== -1;
                            updateBasicData({
                                updateType: newVal,
                                ...(nextIsShuffle ? {} : { monitorMode: false }),
                            });
                        }}
                        style={{ width: '120px' }}
                    />
                    {(isShuffleUpdateType()) && (
                        <Toggle
                            id='Toggle-Monitor-Mode'
                            label='Monitor'
                            checked={basicData.monitorMode}
                            labelTooltip='For shuffle modes, monitor will monitor library changes and include/exclude items between scheduled rebuilds. (Performance hit)'
                            onToggled={c => {
                                updateBasicData({
                                    monitorMode: c
                                })
                            }} />
                    )}
                </Inline>
            </Collapsible>
            <Collapsible
                trigger="Sorting"
                open={basicData.uiSections.sort}
                openedClassName='Window_look'
                contentOuterClassName={basicData.uiSections.sort ? '' : 'Hide_window'}
                onTriggerOpening={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        sort: true
                    },
                })
                }
                onTriggerClosing={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        sort: false
                    },
                })
                }
            >
                <Inline>
                    {(basicData.smartType === "Playlist" && basicData.updateType !== 'Live') && (
                        <>
                            <Toggle
                                id="Toggle-Sort"
                                label='Sort by:'
                                checked={basicData.newItemOrder.hasSort}
                                labelTooltip={isShuffleUpdateType() ? 'Sort all items by' : 'Sort newly added items by'}
                                onToggled={c => {
                                    updateBasicData({
                                        newItemOrder: {
                                            ...basicData.newItemOrder,
                                            hasSort: c,
                                            orderBy: ordersBy[0]
                                        }
                                    })
                                    if (c)
                                        updateBasicData({
                                            limit: {
                                                ...basicData.limit,
                                                hasLimit: false
                                            }
                                        })

                                }}
                            />
                            <Select
                                label={isShuffleUpdateType() ? 'Sort all items by:' : 'Sort newly added items by:'}
                                disabled={!basicData.newItemOrder.hasSort}
                                maxWidth={true}
                                values={ordersBy}
                                value={basicData.newItemOrder.orderBy}
                                onChange={newVal =>
                                    updateBasicData({
                                        newItemOrder: {
                                            ...basicData.newItemOrder,
                                            orderBy: newVal,
                                        },
                                    })
                                }
                            />

                        </>
                    )}
                    <Toggle
                        id="Toggle-Limit"
                        label='Limited:'
                        checked={basicData.limit.hasLimit}
                        labelTooltip='Limit the amount if items ordered by the Limit Order'
                        onToggled={c => {
                            updateBasicData({
                                limit: {
                                    ...basicData.limit,
                                    hasLimit: c,
                                    orderBy: ordersBy[0]
                                }
                            })

                            if (c)
                                updateBasicData({
                                    newItemOrder: {
                                        ...basicData.newItemOrder,
                                        hasSort: false
                                    }
                                })

                        }}
                    />
                    <Input
                        disabled={!basicData.limit.hasLimit}
                        maxWidth={true}
                        value={basicData.limit.maxItems}
                        label="Max items:"
                        type="number"
                        onBlur={e =>
                            updateBasicData({
                                limit: {
                                    ...basicData.limit,
                                    maxItems: Number(e.target.value)
                                },
                            })
                        }
                    />
                    <Select
                        disabled={!basicData.limit.hasLimit}
                        maxWidth={true}
                        values={ordersBy}
                        label="Limit Order:"
                        value={basicData.limit.orderBy}
                        onChange={newVal =>
                            updateBasicData({
                                limit: {
                                    ...basicData.limit,
                                    orderBy: newVal,
                                },
                            })
                        }
                    />
                </Inline>
                <Inline>
                    <Toggle
                        id="Toggle-NextUp"
                        label="Next Up per Series:"
                        checked={Boolean(groupOptions.nextUpPerSeries)}
                        labelTooltip="For TV episodes, keep only the next unwatched episode per series."
                        onToggled={c =>
                            updateBasicData({
                                groupOptions: {
                                    ...groupOptions,
                                    nextUpPerSeries: c,
                                },
                            })
                        }
                    />
                    {groupOptions.nextUpPerSeries && (
                        <Toggle
                            id="Toggle-SkipSpecials"
                            label="Skip Specials (S0):"
                            checked={groupOptions.skipSpecialsInNextUp !== false}
                            labelTooltip="Ignore Season 0 specials when picking the next episode."
                            onToggled={c =>
                                updateBasicData({
                                    groupOptions: {
                                        ...groupOptions,
                                        skipSpecialsInNextUp: c,
                                    },
                                })
                            }
                        />
                    )}
                    <Select
                        label="Group Cap By:"
                        values={GroupByModes.map(x => x)}
                        value={groupOptions.groupBy || 'None'}
                        onChange={newVal =>
                            updateBasicData({
                                groupOptions: {
                                    ...groupOptions,
                                    groupBy: newVal as GroupByMode,
                                    maxItemsPerGroup: newVal !== 'None' && (!groupOptions.maxItemsPerGroup || groupOptions.maxItemsPerGroup < 1)
                                        ? 1
                                        : groupOptions.maxItemsPerGroup,
                                },
                            })
                        }
                        style={{ width: '140px' }}
                    />
                    {groupOptions.groupBy && groupOptions.groupBy !== 'None' && (
                        <Input
                            maxWidth={true}
                            type="number"
                            min={1}
                            label="Max per group:"
                            value={groupOptions.maxItemsPerGroup || 1}
                            onChange={e => {
                                const parsed = Number(e.target.value);
                                if (Number.isFinite(parsed) && parsed >= 1) {
                                    updateBasicData({
                                        groupOptions: {
                                            ...groupOptions,
                                            maxItemsPerGroup: Math.floor(parsed),
                                        },
                                    });
                                }
                            }}
                            onBlur={e =>
                                updateBasicData({
                                    groupOptions: {
                                        ...groupOptions,
                                        maxItemsPerGroup: Math.max(1, Math.floor(Number(e.target.value) || 1)),
                                    },
                                })
                            }
                        />
                    )}
                </Inline>
            </Collapsible>
            <Collapsible
                trigger="Rules"
                open={basicData.uiSections.rules}
                openedClassName='Window_look'
                contentOuterClassName={basicData.uiSections.rules ? '' : 'Hide_window'}
                onTriggerOpening={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        rules: true
                    },
                })
                }
                onTriggerClosing={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        rules: false
                    },
                })
                }
            >
                <TreeView
                    data={rulesTree}
                    renderNodeContent={nodeData => <RuleTreeNodeContent node={nodeData} />}
                    onExpandedChange={(node, isExpanded) => changeExpand(node, isExpanded)}
                    overrides={{
                        Node: {
                            props: {
                                overrides: {
                                    ContentContainer: {
                                        props: {
                                            renderGroupHeader: nodeData => (
                                                <GroupContentHeader node={nodeData} />
                                            ),
                                        },
                                    },
                                },
                            },
                        },
                    }}
                />
                <div style={{ marginTop: '12px', paddingTop: '8px', borderTop: '1px solid rgba(128,128,128,0.25)' }}>
                    <Inline>
                        <Button
                            type="button"
                            disabled={previewLoading}
                            onClick={() => runPreview()}
                        >
                            {previewLoading ? 'Previewing...' : 'Preview Matches (Dry-Run)'}
                        </Button>
                        {previewResult && (
                            <span style={{ marginLeft: '12px', opacity: 0.9 }}>
                                Scanned: {previewResult.totalCandidates} · Matched: {previewResult.matchedBeforeGrouping} · Final: <strong>{previewResult.finalCount}</strong> ({previewResult.durationMs} ms)
                            </span>
                        )}
                    </Inline>
                    {previewError && (
                        <div style={{ color: '#e74c3c', marginTop: '6px' }}>{previewError}</div>
                    )}
                    {previewResult && (
                        <div style={{ marginTop: '8px', padding: '8px 10px', borderRadius: '6px', backgroundColor: 'rgba(128,128,128,0.1)' }}>
                            {previewResult.ruleBreakdown && previewResult.ruleBreakdown.length > 0 && (
                                <div style={{ marginBottom: '8px' }}>
                                    <div style={{ fontWeight: 600, marginBottom: '4px' }}>Rule Breakdown:</div>
                                    {previewResult.ruleBreakdown.map((rb, idx) => (
                                        <div key={idx} style={{ fontSize: '0.88em', opacity: 0.9 }}>
                                            {rb.ruleLabel}: <strong>{rb.matchedCount}</strong> / {rb.totalEvaluated}
                                        </div>
                                    ))}
                                </div>
                            )}
                            <div style={{ fontWeight: 600, marginBottom: '4px' }}>
                                Matched Sample ({previewResult.items.length} of {previewResult.finalCount}):
                            </div>
                            {previewResult.items.length === 0 ? (
                                <div style={{ opacity: 0.75, fontSize: '0.9em' }}>No items matched current rules.</div>
                            ) : (
                                <ul style={{ maxHeight: '200px', overflowY: 'auto', margin: 0, paddingLeft: '18px', fontSize: '0.9em' }}>
                                    {previewResult.items.map((it, idx) => {
                                        const epTag = it.seriesName
                                            ? `${it.seriesName}${it.seasonNumber != null && it.episodeNumber != null ? ` S${String(it.seasonNumber).padStart(2, '0')}E${String(it.episodeNumber).padStart(2, '0')}` : ''} - `
                                            : '';
                                        const yearTag = it.year ? ` (${it.year})` : '';
                                        const ratingTag = it.communityRating ? ` · ${it.communityRating.toFixed(1)}` : '';
                                        return (
                                            <li key={`${it.id}-${idx}`}>
                                                {epTag}{it.name}{yearTag}{ratingTag}
                                            </li>
                                        );
                                    })}
                                </ul>
                            )}
                        </div>
                    )}
                </div>
            </Collapsible>
            <Collapsible
                trigger="Notes"
                open={basicData.uiSections.notes}
                openedClassName='Window_look'
                contentOuterClassName={basicData.uiSections.notes ? '' : 'Hide_window'}
                onTriggerOpening={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        notes: true
                    },
                })
                }
                onTriggerClosing={() => updateBasicData({
                    uiSections: {
                        ...basicData.uiSections,
                        notes: false
                    },
                })
                }
            >
                <TextArea
                    html={basicData.notes}
                    onValueChange={(html) => {
                        updateBasicData({
                            notes: html
                        })
                    }}
                    onError={(e) => {
                        showError({ label: "Error saving note", content: e, modal: true });
                    }}
                />
            </Collapsible>
        </>
    );
};

const GroupContentHeader: React.FC<{ node: TreeNodeData<RuleOrRuleGroup> }> = props => {
    const playlistContext = React.useContext(PlaylistContext);
    const nodeData = props.node.data;
    return (
        <>
            {nodeData.kind === 'ruleGroup' && (
                <AutoSize>
                    <Select
                        title='All items need to match under an "All" group but only one needs to match in an "Any" group for the item to be matched successfully'
                        values={RuleMatchTypes.map(x => x)}
                        value={nodeData.matchMode || defaultGroupMatchType}
                        onChange={newVal => playlistContext.changeMatchMode(nodeData, newVal)}
                        style={{ minWidth: '76px' }}
                    />
                </AutoSize>
            )}
        </>
    );
};
