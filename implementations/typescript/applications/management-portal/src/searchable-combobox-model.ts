/** Keys are opaque native identities. Searching changes labels only, never keys. */
export interface SearchableComboboxOption {
  readonly key: string;
  readonly label: string;
  readonly description?: string | undefined;
  readonly disabled?: boolean | undefined;
}

export interface SearchableComboboxState {
  readonly scopeKey: string;
  readonly open: boolean;
  readonly query: string;
  readonly activeKey?: string | undefined;
}

export interface SearchableComboboxModel {
  readonly options: readonly SearchableComboboxOption[];
  readonly matches: readonly SearchableComboboxOption[];
  readonly selected?: SearchableComboboxOption | undefined;
  readonly maximumChoices: number;
  readonly truncated: boolean;
  readonly atLimit: boolean;
}

export const maximumSearchableComboboxChoices = 500;
export const maximumSearchableComboboxQueryLength = 128;

export function createSearchableComboboxState(scopeKey: string): SearchableComboboxState {
  return { scopeKey, open: false, query: "" };
}

/** Use during render as well as cleanup, so a changed private scope cannot paint an old query. */
export function currentSearchableComboboxState(state: SearchableComboboxState, scopeKey: string, blocked: boolean): SearchableComboboxState {
  if (state.scopeKey !== scopeKey || blocked && (state.open || state.query !== "" || state.activeKey !== undefined)) {
    return createSearchableComboboxState(scopeKey);
  }
  return state;
}

export function boundSearchableComboboxQuery(query: string): string {
  return query.slice(0, maximumSearchableComboboxQueryLength);
}

export function searchableComboboxModel(input: {
  readonly options: readonly SearchableComboboxOption[];
  readonly selectedKey?: string | undefined;
  readonly pinnedOption?: SearchableComboboxOption | undefined;
  readonly query?: string | undefined;
  readonly maximumChoices?: number | undefined;
}): SearchableComboboxModel {
  const maximumChoices = input.maximumChoices ?? maximumSearchableComboboxChoices;
  if (!Number.isSafeInteger(maximumChoices) || maximumChoices < 1 || maximumChoices > maximumSearchableComboboxChoices) {
    throw new RangeError("Supply a finite loaded-choice limit from 1 through 500.");
  }
  const options: SearchableComboboxOption[] = [];
  const keys = new Set<string>();
  for (const option of input.options.slice(0, maximumChoices)) {
    if (!keys.has(option.key)) { options.push(option); keys.add(option.key); }
  }
  let truncated = input.options.length > maximumChoices;
  const pinned = input.pinnedOption?.key === input.selectedKey ? input.pinnedOption : undefined;
  if (pinned !== undefined && !keys.has(pinned.key)) {
    if (options.length === maximumChoices) { options.pop(); truncated = true; }
    options.unshift(pinned);
  }
  const tokens = searchText(boundSearchableComboboxQuery(input.query ?? "")).trim().split(/\s+/u).filter(Boolean);
  const matches = tokens.length === 0 ? options : options.filter(option => {
    const text = searchText(option.label + " " + (option.description ?? ""));
    return tokens.every(token => text.includes(token));
  });
  return { options, matches, selected: options.find(option => option.key === input.selectedKey), maximumChoices,
    truncated, atLimit: options.length >= maximumChoices || truncated };
}

export function moveSearchableComboboxActive(options: readonly SearchableComboboxOption[], activeKey: string | undefined,
  direction: "next" | "previous"): string | undefined {
  const enabled = options.filter(option => !option.disabled);
  if (enabled.length === 0) { return undefined; }
  const index = enabled.findIndex(option => option.key === activeKey);
  if (index < 0) { return direction === "next" ? enabled[0]!.key : enabled.at(-1)!.key; }
  return enabled[(index + (direction === "next" ? 1 : -1) + enabled.length) % enabled.length]!.key;
}

/** Recheck the current filtered page when committing a keyboard or pointer choice. */
export function selectableSearchableComboboxOption(model: SearchableComboboxModel, key: string | undefined): SearchableComboboxOption | undefined {
  return key === undefined ? undefined : model.matches.find(option => option.key === key && !option.disabled);
}

function searchText(value: string): string {
  return value.normalize("NFKC").toLowerCase();
}
