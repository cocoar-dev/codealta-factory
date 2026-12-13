// Edits replace immutable definitions, so the history can share unchanged blocks and routes.
// Keep history on the draft: changing workflows, discarding or loading a different file clears it.
const limit = 100;
export function changeDraft(draft, change, group = null) {
    if (!draft?.definition) return draft;
    const definition = change(draft.definition);
    if (definition === draft.definition) return draft;
    const past = draft.past ?? [];
    return {...draft, definition, dirty: true, future: [], group,
        saved: draft.saved ?? draft.definition,
        past: group && group === draft.group ? past : [...past.slice(1 - limit), draft.definition]};
}

export function travel(draft, redo) {
    const [from, to] = redo ? ["future", "past"] : ["past", "future"];
    if (!draft?.[from]?.length) return draft;
    const definition = draft[from].at(-1);
    return {...draft, definition, dirty: draft.fresh || definition !== draft.saved, group: null,
        [from]: draft[from].slice(0, -1), [to]: [...draft[to], draft.definition]};
}
