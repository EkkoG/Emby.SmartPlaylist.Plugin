import { Playlist } from '~/app/types/playlist';
import { createPlaylist } from '~/app/types/playlist.factory';
import {
    CriteriaValue,
    GroupMatchMode,
    Rule,
    RuleCriteriaDefinition,
    RuleOrRuleGroup,
} from '~/app/types/rule';
import { createRuleGroup } from '~/app/types/rule.factory';
import {
    addChildNode,
    addNewNode,
} from '~/common/components/TreeView/actions/treeViewData.actions';
import { createTreeNodeData } from '~/common/components/TreeView/types/tree.factory';
import { TreeViewData } from '~/common/components/TreeView/types/tree';
import { Guid } from '~/common/helpers/guid';
import { defaultGroupOptions, defaultPlaylistLimit } from '~/app/app.const';

export type StarterTemplateSpec = {
    id: string;
    title: string;
    description: string;
    badge: string;
    smartType: 'Playlist' | 'Collection';
    build(defs: RuleCriteriaDefinition[]): Playlist;
};

type SimpleRuleSpec = {
    criteriaName: string;
    operatorName: string;
    value: CriteriaValue;
};

function resolveValueFromDefinition(def: RuleCriteriaDefinition | undefined, fallback: CriteriaValue): CriteriaValue {
    if (!def || !Array.isArray(def.values) || def.values.length === 0) {
        return fallback;
    }

    if (fallback.kind === 'listMapValue') {
        const wantVal = (fallback.value || '').toLowerCase();
        const wantMap = (fallback.map || '').toLowerCase();
        const matched = def.values.find((v: any) =>
            v && v.kind === 'listMapValue'
            && (String(v.value || '').toLowerCase() === wantVal
                || String(v.map || '').toLowerCase() === wantMap)
        );
        if (matched) return { ...matched };
    } else if (fallback.kind === 'listValue') {
        const wantVal = (fallback.value || '').toLowerCase();
        const matched = def.values.find((v: any) =>
            v && v.kind === 'listValue'
            && String(v.value || '').toLowerCase() === wantVal
        );
        if (matched) return { ...matched };
    }

    return fallback;
}

function makeRule(defs: RuleCriteriaDefinition[], spec: SimpleRuleSpec): Rule {
    const def = defs.find(d => d.name.toLowerCase() === spec.criteriaName.toLowerCase());
    const op = def?.type?.operators?.find(o => o.name.toLowerCase() === spec.operatorName.toLowerCase());
    const resolvedVal = resolveValueFromDefinition(def, spec.value);
    return {
        id: Guid.newGuid(),
        kind: 'rule',
        criteria: {
            name: def ? def.name : spec.criteriaName,
            operator: op || {
                name: spec.operatorName,
                type: resolvedVal.kind as any,
                defaultValue: resolvedVal,
            },
            value: resolvedVal,
            userId: '',
        },
    };
}

function buildFlatTree(
    defs: RuleCriteriaDefinition[],
    matchMode: GroupMatchMode,
    specs: SimpleRuleSpec[],
): TreeViewData<RuleOrRuleGroup> {
    const rootNode = createTreeNodeData({
        id: Guid.newGuid(),
        data: createRuleGroup({ matchMode }),
    });

    let tree: TreeViewData<RuleOrRuleGroup> = { byId: {}, rootIds: [] };
    tree = addNewNode(tree, rootNode);

    let prevChild: any = undefined;
    for (const s of specs) {
        const child = createTreeNodeData({
            id: Guid.newGuid(),
            data: makeRule(defs, s),
        });
        tree = addChildNode(tree, tree.byId[rootNode.id], child, prevChild);
        prevChild = tree.byId[child.id];
    }

    return tree;
}

function buildNestedTree(
    defs: RuleCriteriaDefinition[],
    rootMode: GroupMatchMode,
    topRules: SimpleRuleSpec[],
    subGroupMode: GroupMatchMode,
    subRules: SimpleRuleSpec[],
): TreeViewData<RuleOrRuleGroup> {
    const rootNode = createTreeNodeData({
        id: Guid.newGuid(),
        data: createRuleGroup({ matchMode: rootMode }),
    });

    let tree: TreeViewData<RuleOrRuleGroup> = { byId: {}, rootIds: [] };
    tree = addNewNode(tree, rootNode);

    let prevTop: any = undefined;
    for (const s of topRules) {
        const child = createTreeNodeData({
            id: Guid.newGuid(),
            data: makeRule(defs, s),
        });
        tree = addChildNode(tree, tree.byId[rootNode.id], child, prevTop);
        prevTop = tree.byId[child.id];
    }

    const subGroup = createTreeNodeData({
        id: Guid.newGuid(),
        data: createRuleGroup({ matchMode: subGroupMode }),
    });
    tree = addChildNode(tree, tree.byId[rootNode.id], subGroup, prevTop);

    let prevSub: any = undefined;
    for (const s of subRules) {
        const child = createTreeNodeData({
            id: Guid.newGuid(),
            data: makeRule(defs, s),
        });
        tree = addChildNode(tree, tree.byId[subGroup.id], child, prevSub);
        prevSub = tree.byId[child.id];
    }

    return tree;
}

export const STARTER_TEMPLATES: StarterTemplateSpec[] = [
    {
        id: 'unwatched-4k-hdr-movies',
        title: 'Unwatched 4K HDR Movies',
        description: 'Unplayed 4K movies with HDR / Dolby Vision video streams, refreshed daily.',
        badge: 'Playlist · Daily',
        smartType: 'Playlist',
        build: defs => ({
            ...createPlaylist(),
            name: 'Unwatched 4K HDR Movies',
            smartType: 'Playlist',
            updateType: 'Daily',
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                { criteriaName: 'Played', operatorName: 'is false', value: { kind: 'bool', value: false } },
                { criteriaName: 'Resolution Height', operatorName: 'is greater than', value: { kind: 'number', value: 2000 } },
                { criteriaName: 'Stream: Video Range', operatorName: 'is', value: { numValue: 0, kind: 'listValue', value: 'HDR' } },
            ]),
        }),
    },
    {
        id: 'next-up-tv-queue',
        title: 'Next Up TV Queue',
        description: 'One next unwatched episode per TV series (skipping Specials), synced live.',
        badge: 'Playlist · Next Up',
        smartType: 'Playlist',
        build: defs => ({
            ...createPlaylist(),
            name: 'Next Up TV Queue',
            smartType: 'Playlist',
            updateType: 'Live',
            groupOptions: {
                ...defaultGroupOptions,
                nextUpPerSeries: true,
                skipSpecialsInNextUp: true,
            },
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Episode', value: 'Episode', kind: 'listMapValue' } as CriteriaValue },
            ]),
        }),
    },
    {
        id: 'mixed-movies-and-series-collection',
        title: 'Top-Rated Movies & TV Shows',
        description: 'Combines high-rated Movies and TV Series (rolled up from episodes) into one Collection.',
        badge: 'Collection · Series Roll-Up',
        smartType: 'Collection',
        build: defs => ({
            ...createPlaylist(),
            name: 'Top-Rated Movies & TV',
            smartType: 'Collection',
            collectionMode: 'Series',
            updateType: 'Daily',
            rulesTree: buildNestedTree(
                defs,
                'All',
                [
                    { criteriaName: 'Rating (Community)', operatorName: 'is greater than', value: { kind: 'number', value: 7.5 } },
                ],
                'Any',
                [
                    { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                    { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Episode', value: 'Episode', kind: 'listMapValue' } as CriteriaValue },
                ],
            ),
        }),
    },
    {
        id: 'recent-top-movies',
        title: 'Recently Added Top Movies',
        description: 'Up to 30 movies added in the last 30 days with Community Rating above 7.5.',
        badge: 'Playlist · Limit 30',
        smartType: 'Playlist',
        build: defs => ({
            ...createPlaylist(),
            name: 'Recently Added Top Movies',
            smartType: 'Playlist',
            updateType: 'Daily',
            limit: {
                ...defaultPlaylistLimit,
                hasLimit: true,
                maxItems: 30,
                orderBy: 'Added date desc',
            },
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                { criteriaName: 'Date Added', operatorName: 'is in the last', value: { kind: 'lastPeriod', value: 30, periodType: 'days' } },
                { criteriaName: 'Rating (Community)', operatorName: 'is greater than', value: { kind: 'number', value: 7.5 } },
            ]),
        }),
    },
    {
        id: 'diverse-director-picks',
        title: 'Diverse Unwatched Picks (Max 1 per Director)',
        description: 'Top 25 unwatched movies by rating, capped at 1 film per director for variety.',
        badge: 'Playlist · Per-Group Cap',
        smartType: 'Playlist',
        build: defs => ({
            ...createPlaylist(),
            name: 'Diverse Unwatched Picks',
            smartType: 'Playlist',
            updateType: 'Daily',
            limit: {
                ...defaultPlaylistLimit,
                hasLimit: true,
                maxItems: 25,
                orderBy: 'Community rating desc',
            },
            groupOptions: {
                ...defaultGroupOptions,
                groupBy: 'Director',
                maxItemsPerGroup: 1,
            },
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                { criteriaName: 'Played', operatorName: 'is false', value: { kind: 'bool', value: false } },
            ]),
        }),
    },
    {
        id: 'seasonal-december-collection',
        title: 'Annual December Holiday Collection',
        description: 'Automatically populates every December (12-01 to 12-31) and clears in January.',
        badge: 'Collection · Annual Period',
        smartType: 'Collection',
        build: defs => ({
            ...createPlaylist(),
            name: 'December Holiday Picks',
            smartType: 'Collection',
            updateType: 'Daily',
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Current Date', operatorName: 'is in annual period', value: { kind: 'annualDateRange', fromMonth: 12, fromDay: 1, toMonth: 12, toDay: 31 } },
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                { criteriaName: 'Tag', operatorName: 'contains', value: { kind: 'string', value: 'Christmas' } },
            ]),
        }),
    },
    {
        id: 'missing-subtitles-audit',
        title: 'Missing Subtitles Audit',
        description: 'Finds movies in your library that have no embedded or external subtitle streams.',
        badge: 'Playlist · Maintenance',
        smartType: 'Playlist',
        build: defs => ({
            ...createPlaylist(),
            name: 'Audit: Missing Subtitles',
            smartType: 'Playlist',
            updateType: 'Manual',
            rulesTree: buildFlatTree(defs, 'All', [
                { criteriaName: 'Media Type', operatorName: 'is', value: { map: 'Movie', value: 'Movie', kind: 'listMapValue' } as CriteriaValue },
                { criteriaName: 'Has Subtitles', operatorName: 'is false', value: { kind: 'bool', value: false } },
            ]),
        }),
    },
];
