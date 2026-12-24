import * as React from 'react';
import { AnnualDateRangeValue } from '~/app/types/rule';
import { Select } from '~/common/components/Select';
import { Label } from '~/common/components/Label';

type AnnualDateRangeProps = {
    value: AnnualDateRangeValue;
    onChange(value: AnnualDateRangeValue): void;
};

const MONTHS = ['01', '02', '03', '04', '05', '06', '07', '08', '09', '10', '11', '12'];

function daysInLeapYearMonth(month: number): string[] {
    const maxDay = new Date(2024, month, 0).getDate();
    const days: string[] = [];
    for (let i = 1; i <= maxDay; i++) {
        days.push(i < 10 ? '0' + i : String(i));
    }
    return days;
}

function pad2(n: number): string {
    return n < 10 ? '0' + n : String(n);
}

export const AnnualDateRange: React.FC<AnnualDateRangeProps> = props => {
    const fromMonth = Math.min(12, Math.max(1, Number(props.value?.fromMonth) || 12));
    const toMonth = Math.min(12, Math.max(1, Number(props.value?.toMonth) || 12));
    const fromDays = daysInLeapYearMonth(fromMonth);
    const toDays = daysInLeapYearMonth(toMonth);
    const fromDay = Math.min(fromDays.length, Math.max(1, Number(props.value?.fromDay) || 1));
    const toDay = Math.min(toDays.length, Math.max(1, Number(props.value?.toDay) || 31));

    const emit = (fm: number, fd: number, tm: number, td: number) => {
        const clampedFd = Math.min(daysInLeapYearMonth(fm).length, Math.max(1, fd));
        const clampedTd = Math.min(daysInLeapYearMonth(tm).length, Math.max(1, td));
        props.onChange({
            kind: 'annualDateRange',
            fromMonth: fm,
            fromDay: clampedFd,
            toMonth: tm,
            toDay: clampedTd,
        });
    };

    return (
        <div className="annual-date-range">
            <Select
                values={MONTHS}
                value={pad2(fromMonth)}
                onChange={v => emit(Number(v), fromDay, toMonth, toDay)}
                style={{ width: '58px' }}
            />
            <Label>-</Label>
            <Select
                values={fromDays}
                value={pad2(fromDay)}
                onChange={v => emit(fromMonth, Number(v), toMonth, toDay)}
                style={{ width: '58px' }}
            />
            <Label>to:</Label>
            <Select
                values={MONTHS}
                value={pad2(toMonth)}
                onChange={v => emit(fromMonth, fromDay, Number(v), toDay)}
                style={{ width: '58px' }}
            />
            <Label>-</Label>
            <Select
                values={toDays}
                value={pad2(toDay)}
                onChange={v => emit(fromMonth, fromDay, toMonth, Number(v))}
                style={{ width: '58px' }}
            />
        </div>
    );
};
