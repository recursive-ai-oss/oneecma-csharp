namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>The <c>Temporal</c> namespace, written from the Temporal proposal text. Parsed the first time a program's types reach it.</summary>
internal static partial class LibSource
{
    public const string Temporal = """
        export type RoundingMode = "ceil" | "floor" | "expand" | "trunc" | "halfCeil" | "halfFloor" | "halfExpand" | "halfTrunc" | "halfEven";
        export type DateUnit = "year" | "years" | "month" | "months" | "week" | "weeks" | "day" | "days";
        export type TimeUnit = "hour" | "hours" | "minute" | "minutes" | "second" | "seconds" | "millisecond" | "milliseconds" | "microsecond" | "microseconds" | "nanosecond" | "nanoseconds";
        export type Unit = DateUnit | TimeUnit;
        export type SmallestUnit = Unit | string;
        export type Overflow = "constrain" | "reject" | string;
        export type Disambiguation = "compatible" | "earlier" | "later" | "reject" | string;
        export type OffsetOption = "prefer" | "use" | "ignore" | "reject" | string;
        export interface AssignmentOptions { overflow?: Overflow; }
        export interface ZonedAssignmentOptions { overflow?: Overflow; disambiguation?: Disambiguation; offset?: OffsetOption; }
        export interface DifferenceOptions { largestUnit?: Unit | "auto" | string; smallestUnit?: SmallestUnit; roundingIncrement?: number; roundingMode?: RoundingMode | string; }
        export interface RoundOptions { smallestUnit?: SmallestUnit; roundingIncrement?: number; roundingMode?: RoundingMode | string; }
        export type RelativeTo = PlainDate | PlainDateTime | ZonedDateTime | PlainDateLike | ZonedDateTimeLike | string;
        export interface DurationRoundOptions extends DifferenceOptions { relativeTo?: RelativeTo; }
        export interface DurationTotalOptions { unit: Unit | string; relativeTo?: RelativeTo; }
        export interface DurationArithmeticOptions { relativeTo?: RelativeTo; }
        export interface SecondsStringOptions { fractionalSecondDigits?: "auto" | number; smallestUnit?: SmallestUnit; roundingMode?: RoundingMode | string; }
        export interface CalendarStringOptions { calendarName?: "auto" | "always" | "never" | "critical" | string; }
        export interface ZonedStringOptions extends SecondsStringOptions, CalendarStringOptions { offset?: "auto" | "never" | string; timeZoneName?: "auto" | "never" | "critical" | string; }

        export interface DurationLike {
          years?: number; months?: number; weeks?: number; days?: number; hours?: number; minutes?: number; seconds?: number;
          milliseconds?: number; microseconds?: number; nanoseconds?: number;
        }
        export type DurationArg = Duration | DurationLike | string;
        export interface Duration {
          readonly years: number; readonly months: number; readonly weeks: number; readonly days: number; readonly hours: number;
          readonly minutes: number; readonly seconds: number; readonly milliseconds: number; readonly microseconds: number; readonly nanoseconds: number;
          readonly sign: number; readonly blank: boolean;
          with(durationLike: DurationLike): Duration;
          negated(): Duration; abs(): Duration;
          add(other: DurationArg): Duration; subtract(other: DurationArg): Duration;
          round(roundTo: Unit | DurationRoundOptions): Duration;
          total(totalOf: Unit | DurationTotalOptions): number;
          toString(options?: SecondsStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DurationFormatOptions): string;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var Duration: {
          readonly prototype: Duration;
          new (years?: number, months?: number, weeks?: number, days?: number, hours?: number, minutes?: number, seconds?: number, milliseconds?: number, microseconds?: number, nanoseconds?: number): Duration;
          from(item: DurationArg): Duration;
          compare(one: DurationArg, two: DurationArg, options?: DurationArithmeticOptions): number;
        };

        export type InstantArg = Instant | ZonedDateTime | string;
        export interface Instant {
          readonly epochMilliseconds: number; readonly epochNanoseconds: bigint;
          add(duration: DurationArg): Instant; subtract(duration: DurationArg): Instant;
          until(other: InstantArg, options?: DifferenceOptions): Duration; since(other: InstantArg, options?: DifferenceOptions): Duration;
          round(roundTo: TimeUnit | RoundOptions): Instant;
          equals(other: InstantArg): boolean;
          toString(options?: SecondsStringOptions & { timeZone?: string }): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toZonedDateTimeISO(timeZone: string | ZonedDateTime): ZonedDateTime;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var Instant: {
          readonly prototype: Instant;
          new (epochNanoseconds: bigint): Instant;
          from(item: InstantArg): Instant;
          fromEpochMilliseconds(epochMilliseconds: number): Instant;
          fromEpochNanoseconds(epochNanoseconds: bigint): Instant;
          compare(one: InstantArg, two: InstantArg): number;
        };

        export interface PlainTimeLike { hour?: number; minute?: number; second?: number; millisecond?: number; microsecond?: number; nanosecond?: number; }
        export type PlainTimeArg = PlainTime | PlainDateTime | ZonedDateTime | PlainTimeLike | string;
        export interface PlainTime {
          readonly hour: number; readonly minute: number; readonly second: number; readonly millisecond: number; readonly microsecond: number; readonly nanosecond: number;
          add(duration: DurationArg): PlainTime; subtract(duration: DurationArg): PlainTime;
          with(timeLike: PlainTimeLike, options?: AssignmentOptions): PlainTime;
          until(other: PlainTimeArg, options?: DifferenceOptions): Duration; since(other: PlainTimeArg, options?: DifferenceOptions): Duration;
          round(roundTo: TimeUnit | RoundOptions): PlainTime;
          equals(other: PlainTimeArg): boolean;
          toString(options?: SecondsStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PlainTime: {
          readonly prototype: PlainTime;
          new (hour?: number, minute?: number, second?: number, millisecond?: number, microsecond?: number, nanosecond?: number): PlainTime;
          from(item: PlainTimeArg, options?: AssignmentOptions): PlainTime;
          compare(one: PlainTimeArg, two: PlainTimeArg): number;
        };

        export interface PlainDateLike { era?: string; eraYear?: number; year?: number; month?: number; monthCode?: string; day?: number; calendar?: string; }
        export type PlainDateArg = PlainDate | PlainDateTime | ZonedDateTime | PlainDateLike | string;
        export interface PlainDate {
          readonly calendarId: string; readonly era: string | undefined; readonly eraYear: number | undefined; readonly year: number; readonly month: number;
          readonly monthCode: string; readonly day: number; readonly dayOfWeek: number; readonly dayOfYear: number; readonly weekOfYear: number | undefined;
          readonly yearOfWeek: number | undefined; readonly daysInWeek: number; readonly daysInMonth: number; readonly daysInYear: number; readonly monthsInYear: number; readonly inLeapYear: boolean;
          toPlainYearMonth(): PlainYearMonth; toPlainMonthDay(): PlainMonthDay;
          add(duration: DurationArg, options?: AssignmentOptions): PlainDate; subtract(duration: DurationArg, options?: AssignmentOptions): PlainDate;
          with(dateLike: PlainDateLike, options?: AssignmentOptions): PlainDate;
          withCalendar(calendar: string): PlainDate;
          until(other: PlainDateArg, options?: DifferenceOptions): Duration; since(other: PlainDateArg, options?: DifferenceOptions): Duration;
          equals(other: PlainDateArg): boolean;
          toPlainDateTime(time?: PlainTimeArg): PlainDateTime;
          toZonedDateTime(item: string | { timeZone: string; plainTime?: PlainTimeArg }): ZonedDateTime;
          toString(options?: CalendarStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PlainDate: {
          readonly prototype: PlainDate;
          new (isoYear: number, isoMonth: number, isoDay: number, calendar?: string): PlainDate;
          from(item: PlainDateArg, options?: AssignmentOptions): PlainDate;
          compare(one: PlainDateArg, two: PlainDateArg): number;
        };

        export interface PlainDateTimeLike extends PlainDateLike, PlainTimeLike {}
        export type PlainDateTimeArg = PlainDateTime | PlainDate | ZonedDateTime | PlainDateTimeLike | string;
        export interface PlainDateTime {
          readonly calendarId: string; readonly era: string | undefined; readonly eraYear: number | undefined; readonly year: number; readonly month: number;
          readonly monthCode: string; readonly day: number; readonly hour: number; readonly minute: number; readonly second: number; readonly millisecond: number;
          readonly microsecond: number; readonly nanosecond: number; readonly dayOfWeek: number; readonly dayOfYear: number; readonly weekOfYear: number | undefined;
          readonly yearOfWeek: number | undefined; readonly daysInWeek: number; readonly daysInMonth: number; readonly daysInYear: number; readonly monthsInYear: number; readonly inLeapYear: boolean;
          with(dateTimeLike: PlainDateTimeLike, options?: AssignmentOptions): PlainDateTime;
          withPlainTime(plainTime?: PlainTimeArg): PlainDateTime;
          withCalendar(calendar: string): PlainDateTime;
          add(duration: DurationArg, options?: AssignmentOptions): PlainDateTime; subtract(duration: DurationArg, options?: AssignmentOptions): PlainDateTime;
          until(other: PlainDateTimeArg, options?: DifferenceOptions): Duration; since(other: PlainDateTimeArg, options?: DifferenceOptions): Duration;
          round(roundTo: "day" | TimeUnit | RoundOptions): PlainDateTime;
          equals(other: PlainDateTimeArg): boolean;
          toString(options?: SecondsStringOptions & CalendarStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toZonedDateTime(timeZone: string, options?: { disambiguation?: Disambiguation }): ZonedDateTime;
          toPlainDate(): PlainDate; toPlainTime(): PlainTime;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PlainDateTime: {
          readonly prototype: PlainDateTime;
          new (isoYear: number, isoMonth: number, isoDay: number, hour?: number, minute?: number, second?: number, millisecond?: number, microsecond?: number, nanosecond?: number, calendar?: string): PlainDateTime;
          from(item: PlainDateTimeArg, options?: AssignmentOptions): PlainDateTime;
          compare(one: PlainDateTimeArg, two: PlainDateTimeArg): number;
        };

        export interface ZonedDateTimeLike extends PlainDateTimeLike { offset?: string; timeZone?: string; }
        export type ZonedDateTimeArg = ZonedDateTime | ZonedDateTimeLike | string;
        export interface ZonedDateTime {
          readonly calendarId: string; readonly timeZoneId: string; readonly era: string | undefined; readonly eraYear: number | undefined; readonly year: number; readonly month: number;
          readonly monthCode: string; readonly day: number; readonly hour: number; readonly minute: number; readonly second: number; readonly millisecond: number;
          readonly microsecond: number; readonly nanosecond: number; readonly epochMilliseconds: number; readonly epochNanoseconds: bigint;
          readonly dayOfWeek: number; readonly dayOfYear: number; readonly weekOfYear: number | undefined; readonly yearOfWeek: number | undefined; readonly hoursInDay: number;
          readonly daysInWeek: number; readonly daysInMonth: number; readonly daysInYear: number; readonly monthsInYear: number; readonly inLeapYear: boolean;
          readonly offsetNanoseconds: number; readonly offset: string;
          with(zonedDateTimeLike: ZonedDateTimeLike, options?: ZonedAssignmentOptions): ZonedDateTime;
          withPlainTime(plainTime?: PlainTimeArg): ZonedDateTime;
          withTimeZone(timeZone: string): ZonedDateTime;
          withCalendar(calendar: string): ZonedDateTime;
          add(duration: DurationArg, options?: AssignmentOptions): ZonedDateTime; subtract(duration: DurationArg, options?: AssignmentOptions): ZonedDateTime;
          until(other: ZonedDateTimeArg, options?: DifferenceOptions): Duration; since(other: ZonedDateTimeArg, options?: DifferenceOptions): Duration;
          round(roundTo: "day" | TimeUnit | RoundOptions): ZonedDateTime;
          equals(other: ZonedDateTimeArg): boolean;
          toString(options?: ZonedStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          startOfDay(): ZonedDateTime;
          getTimeZoneTransition(direction: "next" | "previous" | { direction: "next" | "previous" }): ZonedDateTime | null;
          toInstant(): Instant; toPlainDate(): PlainDate; toPlainTime(): PlainTime; toPlainDateTime(): PlainDateTime;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var ZonedDateTime: {
          readonly prototype: ZonedDateTime;
          new (epochNanoseconds: bigint, timeZone: string, calendar?: string): ZonedDateTime;
          from(item: ZonedDateTimeArg, options?: ZonedAssignmentOptions): ZonedDateTime;
          compare(one: ZonedDateTimeArg, two: ZonedDateTimeArg): number;
        };

        export type PlainYearMonthArg = PlainYearMonth | PlainDateLike | string;
        export interface PlainYearMonth {
          readonly calendarId: string; readonly era: string | undefined; readonly eraYear: number | undefined; readonly year: number; readonly month: number;
          readonly monthCode: string; readonly daysInMonth: number; readonly daysInYear: number; readonly monthsInYear: number; readonly inLeapYear: boolean;
          with(yearMonthLike: PlainDateLike, options?: AssignmentOptions): PlainYearMonth;
          add(duration: DurationArg, options?: AssignmentOptions): PlainYearMonth; subtract(duration: DurationArg, options?: AssignmentOptions): PlainYearMonth;
          until(other: PlainYearMonthArg, options?: DifferenceOptions): Duration; since(other: PlainYearMonthArg, options?: DifferenceOptions): Duration;
          equals(other: PlainYearMonthArg): boolean;
          toString(options?: CalendarStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toPlainDate(item: { day: number }): PlainDate;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PlainYearMonth: {
          readonly prototype: PlainYearMonth;
          new (isoYear: number, isoMonth: number, calendar?: string, referenceISODay?: number): PlainYearMonth;
          from(item: PlainYearMonthArg, options?: AssignmentOptions): PlainYearMonth;
          compare(one: PlainYearMonthArg, two: PlainYearMonthArg): number;
        };

        export type PlainMonthDayArg = PlainMonthDay | PlainDateLike | string;
        export interface PlainMonthDay {
          readonly calendarId: string; readonly monthCode: string; readonly day: number;
          with(monthDayLike: PlainDateLike, options?: AssignmentOptions): PlainMonthDay;
          equals(other: PlainMonthDayArg): boolean;
          toString(options?: CalendarStringOptions): string; toJSON(): string;
          toLocaleString(locales?: Intl.LocalesArgument, options?: Intl.DateTimeFormatOptions): string;
          toPlainDate(item: { era?: string; eraYear?: number; year?: number }): PlainDate;
          valueOf(): never;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PlainMonthDay: {
          readonly prototype: PlainMonthDay;
          new (isoMonth: number, isoDay: number, calendar?: string, referenceISOYear?: number): PlainMonthDay;
          from(item: PlainMonthDayArg, options?: AssignmentOptions): PlainMonthDay;
        };

        export declare var Now: {
          timeZoneId(): string;
          instant(): Instant;
          plainDateTimeISO(timeZone?: string): PlainDateTime;
          zonedDateTimeISO(timeZone?: string): ZonedDateTime;
          plainDateISO(timeZone?: string): PlainDate;
          plainTimeISO(timeZone?: string): PlainTime;
          readonly [Symbol.toStringTag]: string;
        };

        """;
}
