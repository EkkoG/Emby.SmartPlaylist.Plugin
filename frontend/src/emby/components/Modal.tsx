import * as React from 'react';
import { ToastContainer } from 'react-toastify';
import { Button } from '~/emby/components/Button';
import './Modal.css';

export type ModalProps = {
    title?: string;
    confirmLabel: string;
    confirmDisable?: boolean;
    onClose(): void;
    onConfirm(): void;
    small?: boolean;
};

export const Modal: React.FC<ModalProps> = props => {
    const isSmall = props.small === true;
    return (
        <>
            <div className="dialogBackdrop dialogBackdropOpened" />
            <div className="dialogContainer">
                <ToastContainer enableMultiContainer containerId="modalToast" />
                <div
                    className={"focuscontainer dialog " + (isSmall ? "dialog-small" : "dialog-fixedSize") + " dialog-medium-tall formDialog opened"}
                    data-lockscroll="true"
                    data-history="true"
                    data-autofocus="true"
                    data-removeonclose="true"
                >
                    <div className="formDialogHeader">
                        <button type="button" is="paper-icon-button-light" onClick={() => props.onClose()}>
                            <i className="md-icon">&#xe5c4;</i>
                        </button>
                        <h3 className="formDialogHeaderTitle">{props.title}</h3>
                    </div>
                    <div className="formDialogContent scrollY">
                        <div className="dialogContentInner">{props.children}</div>
                        <div className="formDialogFooter">
                            <Button
                                type="submit"
                                onClick={() => props.onConfirm()}
                                isBlock={true}
                                class="formDialogFooterItem"
                                disabled={props.confirmDisable}
                            >
                                {props.confirmLabel}
                            </Button>
                        </div>
                    </div>
                </div>
            </div>
        </>
    );
};
