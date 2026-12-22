namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>The <c>Intl</c> namespace, written from ECMA-402. Parsed the first time a program's types reach it.</summary>
internal static partial class LibSource
{
    public const string Intl = """
        export type LocalesArgument = string | Locale | readonly (string | Locale)[] | undefined;
        export type LocaleMatcher = "lookup" | "best fit";
        export interface SupportedLocalesOptions { localeMatcher?: LocaleMatcher; }
        export declare function getCanonicalLocales(locales?: string | readonly string[]): string[];
        export declare function supportedValuesOf(key: "calendar" | "collation" | "currency" | "numberingSystem" | "timeZone" | "unit"): string[];

        export type HourCycle = "h11" | "h12" | "h23" | "h24";
        export interface LocaleOptions {
          language?: string; script?: string; region?: string; variants?: string; calendar?: string; collation?: string;
          hourCycle?: HourCycle; caseFirst?: "upper" | "lower" | "false"; numeric?: boolean; numberingSystem?: string; firstDayOfWeek?: string | number;
        }
        export interface WeekInfo { firstDay: number; weekend: number[]; }
        export interface TextInfo { direction: "ltr" | "rtl" | undefined; }
        export interface Locale {
          readonly baseName: string; readonly calendar?: string; readonly caseFirst?: "upper" | "lower" | "false"; readonly collation?: string;
          readonly hourCycle?: HourCycle; readonly numeric?: boolean; readonly numberingSystem?: string; readonly language: string;
          readonly script?: string; readonly region?: string; readonly variants?: string; readonly firstDayOfWeek?: string;
          getCalendars(): string[]; getCollations(): string[]; getHourCycles(): HourCycle[]; getNumberingSystems(): string[];
          getTextInfo(): TextInfo; getTimeZones(): string[] | undefined; getWeekInfo(): WeekInfo;
          maximize(): Locale; minimize(): Locale; toString(): string;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var Locale: { readonly prototype: Locale; new (tag: string | Locale, options?: LocaleOptions): Locale; };

        export interface CollatorOptions {
          localeMatcher?: LocaleMatcher; usage?: "sort" | "search"; sensitivity?: "base" | "accent" | "case" | "variant";
          ignorePunctuation?: boolean; collation?: string; numeric?: boolean; caseFirst?: "upper" | "lower" | "false";
        }
        export interface ResolvedCollatorOptions {
          locale: string; usage: string; sensitivity: string; ignorePunctuation: boolean; collation: string; numeric: boolean; caseFirst: string;
        }
        export interface Collator {
          compare(x: string, y: string): number;
          resolvedOptions(): ResolvedCollatorOptions;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var Collator: {
          readonly prototype: Collator;
          new (locales?: LocalesArgument, options?: CollatorOptions): Collator;
          (locales?: LocalesArgument, options?: CollatorOptions): Collator;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export type RoundingMode = "ceil" | "floor" | "expand" | "trunc" | "halfCeil" | "halfFloor" | "halfExpand" | "halfTrunc" | "halfEven";
        export type UnitDisplay = "short" | "narrow" | "long";
        export interface NumberFormatOptions {
          localeMatcher?: LocaleMatcher; numberingSystem?: string; style?: "decimal" | "percent" | "currency" | "unit" | string;
          currency?: string; currencyDisplay?: "code" | "symbol" | "narrowSymbol" | "name" | string; currencySign?: "standard" | "accounting" | string;
          unit?: string; unitDisplay?: UnitDisplay | string;
          notation?: "standard" | "scientific" | "engineering" | "compact" | string; compactDisplay?: "short" | "long" | string;
          useGrouping?: boolean | "min2" | "auto" | "always" | string; signDisplay?: "auto" | "never" | "always" | "exceptZero" | "negative" | string;
          minimumIntegerDigits?: number; minimumFractionDigits?: number; maximumFractionDigits?: number;
          minimumSignificantDigits?: number; maximumSignificantDigits?: number;
          roundingIncrement?: number; roundingMode?: RoundingMode | string; roundingPriority?: "auto" | "morePrecision" | "lessPrecision" | string;
          trailingZeroDisplay?: "auto" | "stripIfInteger" | string;
        }
        export interface ResolvedNumberFormatOptions {
          locale: string; numberingSystem: string; style: string; currency?: string; currencyDisplay?: string; currencySign?: string;
          unit?: string; unitDisplay?: string; minimumIntegerDigits: number; minimumFractionDigits?: number; maximumFractionDigits?: number;
          minimumSignificantDigits?: number; maximumSignificantDigits?: number; useGrouping: string | boolean; notation: string;
          compactDisplay?: string; signDisplay: string; roundingIncrement: number; roundingMode: string; roundingPriority: string; trailingZeroDisplay: string;
        }
        export interface NumberFormatPart { type: string; value: string; }
        export interface NumberRangeFormatPart extends NumberFormatPart { source: "startRange" | "endRange" | "shared"; }
        export interface NumberFormat {
          format(value: number | bigint | string): string;
          formatToParts(value?: number | bigint | string): NumberFormatPart[];
          formatRange(start: number | bigint | string, end: number | bigint | string): string;
          formatRangeToParts(start: number | bigint | string, end: number | bigint | string): NumberRangeFormatPart[];
          resolvedOptions(): ResolvedNumberFormatOptions;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var NumberFormat: {
          readonly prototype: NumberFormat;
          new (locales?: LocalesArgument, options?: NumberFormatOptions): NumberFormat;
          (locales?: LocalesArgument, options?: NumberFormatOptions): NumberFormat;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export type LDMLPluralRule = "zero" | "one" | "two" | "few" | "many" | "other";
        export type PluralRuleType = "cardinal" | "ordinal";
        export interface PluralRulesOptions extends NumberFormatOptions { type?: PluralRuleType; }
        export interface ResolvedPluralRulesOptions extends ResolvedNumberFormatOptions { type: PluralRuleType; pluralCategories: LDMLPluralRule[]; }
        export interface PluralRules {
          select(n: number | bigint): LDMLPluralRule;
          selectRange(start: number | bigint, end: number | bigint): LDMLPluralRule;
          resolvedOptions(): ResolvedPluralRulesOptions;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var PluralRules: {
          readonly prototype: PluralRules;
          new (locales?: LocalesArgument, options?: PluralRulesOptions): PluralRules;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export interface ListFormatOptions { localeMatcher?: LocaleMatcher; type?: "conjunction" | "disjunction" | "unit" | string; style?: "long" | "short" | "narrow" | string; }
        export interface ListFormat {
          format(list: Iterable<string>): string;
          formatToParts(list: Iterable<string>): { type: "element" | "literal"; value: string }[];
          resolvedOptions(): { locale: string; type: string; style: string };
          readonly [Symbol.toStringTag]: string;
        }
        export declare var ListFormat: {
          readonly prototype: ListFormat;
          new (locales?: LocalesArgument, options?: ListFormatOptions): ListFormat;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export type RelativeTimeFormatUnit = "year" | "years" | "quarter" | "quarters" | "month" | "months" | "week" | "weeks" | "day" | "days" | "hour" | "hours" | "minute" | "minutes" | "second" | "seconds";
        export interface RelativeTimeFormatOptions { localeMatcher?: LocaleMatcher; numberingSystem?: string; numeric?: "always" | "auto" | string; style?: "long" | "short" | "narrow" | string; }
        export interface RelativeTimeFormatPart { type: string; value: string; unit?: string; }
        export interface RelativeTimeFormat {
          format(value: number, unit: RelativeTimeFormatUnit): string;
          formatToParts(value: number, unit: RelativeTimeFormatUnit): RelativeTimeFormatPart[];
          resolvedOptions(): { locale: string; style: string; numeric: string; numberingSystem: string };
          readonly [Symbol.toStringTag]: string;
        }
        export declare var RelativeTimeFormat: {
          readonly prototype: RelativeTimeFormat;
          new (locales?: LocalesArgument, options?: RelativeTimeFormatOptions): RelativeTimeFormat;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export interface DisplayNamesOptions {
          localeMatcher?: LocaleMatcher; style?: "long" | "short" | "narrow" | string;
          type: "language" | "region" | "script" | "currency" | "calendar" | "dateTimeField" | string;
          fallback?: "code" | "none" | string; languageDisplay?: "dialect" | "standard" | string;
        }
        export interface DisplayNames {
          of(code: string): string | undefined;
          resolvedOptions(): { locale: string; style: string; type: string; fallback: string; languageDisplay?: string };
          readonly [Symbol.toStringTag]: string;
        }
        export declare var DisplayNames: {
          readonly prototype: DisplayNames;
          new (locales: LocalesArgument, options: DisplayNamesOptions): DisplayNames;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export type FieldWidth = "numeric" | "2-digit" | "long" | "short" | "narrow" | string;
        export interface DateTimeFormatOptions {
          localeMatcher?: LocaleMatcher; calendar?: string; numberingSystem?: string; hour12?: boolean; hourCycle?: HourCycle; timeZone?: string;
          weekday?: FieldWidth; era?: FieldWidth; year?: FieldWidth; month?: FieldWidth; day?: FieldWidth; dayPeriod?: FieldWidth;
          hour?: FieldWidth; minute?: FieldWidth; second?: FieldWidth; fractionalSecondDigits?: 1 | 2 | 3 | number;
          timeZoneName?: "short" | "long" | "shortOffset" | "longOffset" | "shortGeneric" | "longGeneric" | string;
          formatMatcher?: "basic" | "best fit" | string;
          dateStyle?: "full" | "long" | "medium" | "short" | string; timeStyle?: "full" | "long" | "medium" | "short" | string;
        }
        export interface ResolvedDateTimeFormatOptions {
          locale: string; calendar: string; numberingSystem: string; timeZone: string; hourCycle?: HourCycle; hour12?: boolean;
          weekday?: string; era?: string; year?: string; month?: string; day?: string; dayPeriod?: string; hour?: string; minute?: string; second?: string;
          fractionalSecondDigits?: number; timeZoneName?: string; dateStyle?: string; timeStyle?: string;
        }
        export interface DateTimeFormatPart { type: string; value: string; }
        export interface DateTimeRangeFormatPart extends DateTimeFormatPart { source: "startRange" | "endRange" | "shared"; }
        export type Formattable = Date | number | Temporal.Instant | Temporal.PlainDate | Temporal.PlainDateTime | Temporal.PlainTime | Temporal.PlainYearMonth | Temporal.PlainMonthDay;
        export interface DateTimeFormat {
          format(date?: Formattable): string;
          formatToParts(date?: Formattable): DateTimeFormatPart[];
          formatRange(startDate: Formattable, endDate: Formattable): string;
          formatRangeToParts(startDate: Formattable, endDate: Formattable): DateTimeRangeFormatPart[];
          resolvedOptions(): ResolvedDateTimeFormatOptions;
          readonly [Symbol.toStringTag]: string;
        }
        export declare var DateTimeFormat: {
          readonly prototype: DateTimeFormat;
          new (locales?: LocalesArgument, options?: DateTimeFormatOptions): DateTimeFormat;
          (locales?: LocalesArgument, options?: DateTimeFormatOptions): DateTimeFormat;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export type DurationUnitStyle = "long" | "short" | "narrow" | "numeric" | "2-digit" | string;
        export interface DurationFormatOptions {
          localeMatcher?: LocaleMatcher; numberingSystem?: string; style?: "long" | "short" | "narrow" | "digital" | string;
          years?: DurationUnitStyle; yearsDisplay?: "always" | "auto" | string; months?: DurationUnitStyle; monthsDisplay?: "always" | "auto" | string;
          weeks?: DurationUnitStyle; weeksDisplay?: "always" | "auto" | string; days?: DurationUnitStyle; daysDisplay?: "always" | "auto" | string;
          hours?: DurationUnitStyle; hoursDisplay?: "always" | "auto" | string; minutes?: DurationUnitStyle; minutesDisplay?: "always" | "auto" | string;
          seconds?: DurationUnitStyle; secondsDisplay?: "always" | "auto" | string; milliseconds?: DurationUnitStyle; millisecondsDisplay?: "always" | "auto" | string;
          microseconds?: DurationUnitStyle; microsecondsDisplay?: "always" | "auto" | string; nanoseconds?: DurationUnitStyle; nanosecondsDisplay?: "always" | "auto" | string;
          fractionalDigits?: number;
        }
        export interface DurationFormat {
          format(duration: Temporal.DurationLike | string): string;
          formatToParts(duration: Temporal.DurationLike | string): { type: string; value: string; unit?: string }[];
          resolvedOptions(): DurationFormatOptions & { locale: string; numberingSystem: string; style: string };
          readonly [Symbol.toStringTag]: string;
        }
        export declare var DurationFormat: {
          readonly prototype: DurationFormat;
          new (locales?: LocalesArgument, options?: DurationFormatOptions): DurationFormat;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        export interface SegmenterOptions { localeMatcher?: LocaleMatcher; granularity?: "grapheme" | "word" | "sentence" | string; }
        export interface SegmentData { segment: string; index: number; input: string; isWordLike?: boolean; }
        export interface Segments { containing(codeUnitIndex?: number): SegmentData | undefined; [Symbol.iterator](): IteratorObject<SegmentData, undefined, unknown>; }
        export interface Segmenter {
          segment(input: string): Segments;
          resolvedOptions(): { locale: string; granularity: string };
          readonly [Symbol.toStringTag]: string;
        }
        export declare var Segmenter: {
          readonly prototype: Segmenter;
          new (locales?: LocalesArgument, options?: SegmenterOptions): Segmenter;
          supportedLocalesOf(locales: LocalesArgument, options?: SupportedLocalesOptions): string[];
        };

        """;
}
