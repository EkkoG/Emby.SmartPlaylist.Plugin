import * as React from 'react';
import { Input } from '~/common/components/Input';
import { isValidDate } from '~/common/helpers/date';

type DateTimeType = 'date' | 'datetime-local';

type DateInputProps = {
    type: DateTimeType;
    value: Date;
    onChange(value: Date): void;
};

function pad2(n: number): string {
    return n < 10 ? `0${n}` : `${n}`;
}

function formatLocalDate(date: Date): string {
    if (isValidDate(date)) {
        return `${date.getFullYear()}-${pad2(date.getMonth() + 1)}-${pad2(date.getDate())}`;
    }
    return '';
}

function parseInputDate(raw: string): Date | null {
    if (!raw) {
        return null;
    }
    const ymd = /^(\d{4})-(\d{2})-(\d{2})$/.exec(raw.trim());
    if (ymd) {
        return new Date(Number(ymd[1]), Number(ymd[2]) - 1, Number(ymd[3]), 0, 0, 0);
    }
    const parsed = new Date(raw);
    return isValidDate(parsed) ? parsed : null;
}

export const DateInput: React.FC<DateInputProps> = props => {
    return (
        <Input
            value={formatLocalDate(props.value)}
            type={props.type}
            onBlur={e => {
                const parsed = parseInputDate(e.target.value);
                if (parsed) {
                    props.onChange(parsed);
                }
            }}
        />
    );
};
