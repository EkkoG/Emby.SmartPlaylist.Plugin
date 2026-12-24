import * as React from 'react';
import { Modal } from '~/emby/components/Modal';
import { STARTER_TEMPLATES, StarterTemplateSpec } from '~/app/templates/starterTemplates';
import { Playlist } from '~/app/types/playlist';
import { RuleCriteriaDefinition } from '~/app/types/rule';

export type TemplatesModalProps = {
    criteriaDefinitions: RuleCriteriaDefinition[];
    isAdmin: boolean;
    onClose(): void;
    onSelect(playlist: Playlist): void;
};

export const TemplatesModal: React.FC<TemplatesModalProps> = props => {
    const visibleTemplates = React.useMemo(
        () => props.isAdmin
            ? STARTER_TEMPLATES
            : STARTER_TEMPLATES.filter(t => t.smartType !== 'Collection'),
        [props.isAdmin],
    );

    const [selectedId, setSelectedId] = React.useState<string>(visibleTemplates[0]?.id || '');

    const handleConfirm = () => {
        const spec: StarterTemplateSpec | undefined = visibleTemplates.find(t => t.id === selectedId);
        if (!spec) {
            props.onClose();
            return;
        }
        props.onSelect(spec.build(props.criteriaDefinitions));
    };

    return (
        <Modal
            title="Starter Templates"
            confirmLabel="Use Template"
            onClose={() => props.onClose()}
            onConfirm={handleConfirm}
            small={true}
        >
            <div style={{ paddingTop: '12px', paddingBottom: '8px', opacity: 0.85 }}>
                Pick a template to pre-fill a new Smart Playlist or Collection. You can customize all rules before saving.
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '8px' }}>
                {visibleTemplates.map(tpl => {
                    const active = tpl.id === selectedId;
                    return (
                        <div
                            key={tpl.id}
                            onClick={() => setSelectedId(tpl.id)}
                            style={{
                                padding: '10px 12px',
                                borderRadius: '6px',
                                cursor: 'pointer',
                                border: active ? '2px solid #52b54b' : '1px solid rgba(128,128,128,0.35)',
                                backgroundColor: active ? 'rgba(82,181,75,0.12)' : 'transparent',
                            }}
                        >
                            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '8px' }}>
                                <strong>{tpl.title}</strong>
                                <span style={{ fontSize: '0.8em', opacity: 0.8 }}>{tpl.badge}</span>
                            </div>
                            <div style={{ fontSize: '0.88em', opacity: 0.82, marginTop: '4px' }}>
                                {tpl.description}
                            </div>
                        </div>
                    );
                })}
            </div>
        </Modal>
    );
};
