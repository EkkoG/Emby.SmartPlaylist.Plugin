import * as React from 'react';
import { useInput } from '~/common/hooks/useInput';

export type InputProps = { label?: string } & React.InputHTMLAttributes<HTMLInputElement> & BaseProps;

export const Input: React.FC<InputProps> = props => {
    const initial = props.value === undefined || props.value === null ? '' : props.value.toString();
    const inputValueProps = useInput(initial);
    const inputType = props.type || 'text';
    const handleChange: React.ChangeEventHandler<HTMLInputElement> = e => {
        if (inputValueProps.onChange) {
            inputValueProps.onChange(e);
        }
        if (props.onChange) {
            props.onChange(e);
        }
    };
    return <input type={inputType} {...props} value={inputValueProps.value} onChange={handleChange} />;
};
