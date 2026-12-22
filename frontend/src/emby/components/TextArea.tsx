import * as React from 'react';
import './TextArea.css';
import { dismissToast } from '~/common/helpers/utils';

type OnValueChange = (text: string) => void;
type OnError = (errorMessage: any) => void;

export type TextAreaProps = { html: string; maxChar?: number; onValueChange: OnValueChange; onError?: OnError };

export const TextArea: React.FC<TextAreaProps> = props => {
    const maxChar = props.maxChar || 256;
    const [text, setText] = React.useState(props.html || '');

    React.useEffect(() => {
        setText(props.html || '');
    }, [props.html]);

    return (
        <textarea
            className="textarea textarea-mono emby-textarea"
            value={text}
            maxLength={maxChar}
            onChange={e => setText(e.target.value)}
            onFocus={() => dismissToast()}
            onBlur={e => {
                try {
                    e.stopPropagation();
                    const raw = e.currentTarget.value || '';
                    if (raw.length > maxChar) {
                        throw new Error('Size limit ' + maxChar + ' exceeded');
                    }
                    props.onValueChange(raw.trim() === '' ? '' : raw);
                } catch (err) {
                    if (props.onError) {
                        props.onError(err);
                    } else {
                        throw err;
                    }
                }
            }}
        />
    );
};
