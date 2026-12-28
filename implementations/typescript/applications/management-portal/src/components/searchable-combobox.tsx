"use client";

import { useEffect, useId, useRef, useState } from "react";
import type { KeyboardEvent } from "react";
import { boundSearchableComboboxQuery, createSearchableComboboxState, currentSearchableComboboxState,
  maximumSearchableComboboxQueryLength, moveSearchableComboboxActive, searchableComboboxModel,
  selectableSearchableComboboxOption } from "../searchable-combobox-model.ts";
import type { SearchableComboboxOption } from "../searchable-combobox-model.ts";

export interface SearchableComboboxProps {
  readonly label: string;
  readonly options: readonly SearchableComboboxOption[];
  readonly selectedKey?: string | undefined;
  readonly pinnedOption?: SearchableComboboxOption | undefined;
  readonly onSelectionChange: (key: string | undefined) => void;
  /** Exact owner/target and protected session identity; never a display label or query. */
  readonly scopeKey: string;
  readonly disabled?: boolean | undefined;
  readonly stale?: boolean | undefined;
  readonly denied?: boolean | undefined;
  readonly loading?: boolean | undefined;
  readonly hasMore?: boolean | undefined;
  readonly onLoadMore?: (() => void) | undefined;
  readonly maximumChoices?: number | undefined;
  readonly clearable?: boolean | undefined;
  readonly placeholder?: string | undefined;
  readonly emptyMessage?: string | undefined;
}

/** A private local query over bounded loaded choices; only an explicit commit changes selection. */
export function SearchableCombobox({ label, options, selectedKey, pinnedOption, onSelectionChange, scopeKey,
  disabled = false, stale = false, denied = false, loading = false, hasMore = false, onLoadMore,
  maximumChoices, clearable = true, placeholder, emptyMessage }: SearchableComboboxProps) {
  const id = useId(), listId = id + "-choices", statusId = id + "-status";
  const input = useRef<HTMLInputElement>(null);
  const [state, setState] = useState(() => createSearchableComboboxState(scopeKey));
  const blocked = disabled || stale || denied;
  const current = currentSearchableComboboxState(state, scopeKey, blocked);
  const scopeCurrent = state.scopeKey === scopeKey;
  const model = searchableComboboxModel({ options: denied || !scopeCurrent ? [] : options, selectedKey,
    pinnedOption: denied || !scopeCurrent ? undefined : pinnedOption, query: current.query, maximumChoices });
  const activeKey = selectableSearchableComboboxOption(model, current.activeKey)?.key
    ?? selectableSearchableComboboxOption(model, selectedKey)?.key
    ?? moveSearchableComboboxActive(model.matches, undefined, "next");
  const activeIndex = model.matches.findIndex(option => option.key === activeKey);
  const expanded = current.open && !blocked;
  const activeId = expanded && activeIndex >= 0 ? `${id}-option-${activeIndex}` : undefined;
  useEffect(() => { setState(value => currentSearchableComboboxState(value, scopeKey, blocked)); }, [scopeKey, blocked]);
  useEffect(() => {
    if (activeId !== undefined) { document.getElementById(activeId)?.scrollIntoView({ block: "nearest" }); }
  }, [activeId]);

  function close() { setState(createSearchableComboboxState(scopeKey)); }
  function open() {
    if (blocked) { return; }
    const all = searchableComboboxModel({ options, selectedKey, pinnedOption, maximumChoices });
    setState({ scopeKey, open: true, query: "", activeKey: selectableSearchableComboboxOption(all, selectedKey)?.key
      ?? moveSearchableComboboxActive(all.matches, undefined, "next") });
  }
  function commit(key: string | undefined) {
    const choice = selectableSearchableComboboxOption(model, key);
    if (blocked || !scopeCurrent || choice === undefined) { return; }
    close(); onSelectionChange(choice.key);
  }
  function keyboard(event: KeyboardEvent<HTMLInputElement>) {
    if (blocked || event.nativeEvent.isComposing) { return; }
    if (event.key === "Escape" && expanded) { event.preventDefault(); event.stopPropagation(); close(); return; }
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const direction = event.key === "ArrowDown" ? "next" : "previous";
      if (!expanded) {
        const all = searchableComboboxModel({ options, selectedKey, pinnedOption, maximumChoices });
        setState({ scopeKey, open: true, query: "", activeKey: moveSearchableComboboxActive(all.matches, undefined, direction) });
      } else { setState({ ...current, activeKey: moveSearchableComboboxActive(model.matches, activeKey, direction) }); }
    } else if (event.key === "Enter") {
      event.preventDefault();
      if (expanded) { commit(activeKey); } else { open(); }
    } else if (event.key === "PageDown" && expanded && canLoadMore) {
      event.preventDefault(); onLoadMore?.();
    } else if (event.key === "Tab") { close(); }
  }
  const status = denied ? "Choices are unavailable in this session."
    : stale ? "Choices need a current authorized read."
    : `${loading ? "Loading choices. " : ""}${model.options.length} loaded choice${model.options.length === 1 ? "" : "s"}. Search covers loaded choices.${expanded ? ` ${model.matches.length} matching.` : ""}${model.atLimit && hasMore || model.truncated ? " Loaded choice limit reached; more choices are not included." : hasMore ? " More choices are available. Press Page Down while searching to load more." : ""}`;
  const canLoadMore = hasMore && !blocked && !loading && !model.atLimit && onLoadMore !== undefined;
  return <div className="searchable-combobox" onBlur={event => {
    if (!event.currentTarget.contains(event.relatedTarget)) { close(); }
  }}>
    <label htmlFor={id}>{label}</label>
    <div className="searchable-combobox-control">
      <input ref={input} id={id} role="combobox" aria-haspopup="listbox" aria-expanded={expanded}
        aria-controls={expanded ? listId : undefined} aria-activedescendant={activeId} aria-autocomplete="list"
        aria-describedby={statusId} autoComplete="off" maxLength={maximumSearchableComboboxQueryLength}
        disabled={blocked} value={denied || !scopeCurrent ? "" : expanded ? current.query : model.selected?.label ?? ""}
        placeholder={placeholder ?? `Search ${label.toLowerCase()}`} onFocus={() => { if (!expanded) { open(); } }}
        onClick={() => { if (!expanded) { open(); } }} onKeyDown={keyboard} onChange={event => {
          if (blocked) { return; }
          const query = boundSearchableComboboxQuery(event.target.value);
          const next = searchableComboboxModel({ options, selectedKey, pinnedOption, query, maximumChoices });
          setState({ scopeKey, open: true, query, activeKey: moveSearchableComboboxActive(next.matches, undefined, "next") });
        }} />
      {selectedKey === undefined || denied || !clearable ? null : <button type="button" className="searchable-combobox-clear" aria-label={`Clear ${label}`}
        disabled={blocked} onMouseDown={event => event.preventDefault()} onClick={() => {
          if (blocked) { return; }
          close(); onSelectionChange(undefined); input.current?.focus();
        }}>Clear</button>}
      <button type="button" className="searchable-combobox-toggle" aria-label={`${expanded ? "Close" : "Show"} ${label} choices`}
        disabled={blocked} aria-expanded={expanded} onMouseDown={event => event.preventDefault()}
        onClick={() => { if (expanded) { close(); } else { open(); input.current?.focus(); } }}>⌄</button>
    </div>
    {expanded ? <div className="searchable-combobox-popup">
      <ul id={listId} role="listbox" aria-label={`${label} choices`} aria-busy={loading} className="searchable-combobox-list">
        {model.matches.map((option, index) => <li key={option.key} id={`${id}-option-${index}`} role="option" data-choice-key={option.key}
          aria-selected={option.key === selectedKey} aria-disabled={option.disabled === true} data-active={option.key === activeKey ? "true" : undefined}
          className="searchable-combobox-option" onMouseDown={event => event.preventDefault()}
          onMouseMove={() => { if (!option.disabled && current.activeKey !== option.key) { setState({ ...current, activeKey: option.key }); } }}
          onClick={() => commit(option.key)}>
          <span className="searchable-combobox-option-label">{option.label}</span>
          {option.description === undefined ? null : <span className="searchable-combobox-option-description">{option.description}</span>}
          {option.key === selectedKey ? <span className="searchable-combobox-selected">Selected</span> : null}
        </li>)}
      </ul>
      {model.matches.length > 0 ? null : <p className="searchable-combobox-empty">{loading ? "Loading choices…" : emptyMessage ?? "No matching loaded choices."}</p>}
      {hasMore ? <button type="button" className="searchable-combobox-more" disabled={!canLoadMore} onClick={() => {
        if (canLoadMore) { onLoadMore?.(); }
      }}>{loading ? "Loading choices…" : "Load more choices"}</button> : null}
    </div> : null}
    <p id={statusId} className="searchable-combobox-status" role="status">{status}</p>
  </div>;
}
