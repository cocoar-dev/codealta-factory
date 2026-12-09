// The form of a rule of .alta/factory/triggers.json in the Triggers panel. The panel shows only some fields of a
// rule; the others (interval, task, targetBranch, commentMarker and fields of later versions) stay as they are.

export const splitTags = text => text.split(",").map(s => s.trim()).filter(Boolean);
export const joinTags = list => (list ?? []).join(", ");

export const formOf = (rule, index, workflow = "") => rule
    ? {index, id: rule.id, kind: rule.kind ?? "github.issue", workflow: rule.workflow ?? "", tag: rule.tag ?? "", cron: rule.cron ?? "",
        startRemove: joinTags(rule.onStart?.removeTags), startAdd: joinTags(rule.onStart?.addTags),
        finishRemove: joinTags(rule.onFinish?.removeTags), finishAdd: joinTags(rule.onFinish?.addTags), enabled: rule.enabled !== false}
    : {index: -1, id: "", kind: "github.issue", workflow, tag: "", cron: "",
        startRemove: "", startAdd: "", finishRemove: "", finishAdd: "", enabled: true};

// The tags of the form, with what else the action held (such as commentMarker); null when nothing is left.
const actionsOf = (old, add, remove) => {
    const kept = Object.fromEntries(Object.entries(old ?? {}).filter(([key, value]) => key !== "addTags" && key !== "removeTags" && value != null));
    const addTags = splitTags(add), removeTags = splitTags(remove);
    return addTags.length || removeTags.length || Object.keys(kept).length ? {...kept, addTags, removeTags} : null;
};

// The rule the form makes of `old`, the rule it edits (none for a new one). A schedule keeps its interval as long as
// no cron is entered, since the panel edits only cron; a tag rule has neither.
export const ruleOf = (form, old = {}) => {
    const schedule = form.kind === "schedule";
    const cron = schedule ? form.cron.trim() : "";
    const rule = {...old, id: form.id.trim(), kind: form.kind, workflow: form.workflow.trim(),
        tag: schedule ? null : form.tag.trim(),
        cron: cron || null,
        onStart: actionsOf(old.onStart, form.startAdd, form.startRemove),
        onFinish: actionsOf(old.onFinish, form.finishAdd, form.finishRemove),
        enabled: form.enabled};
    if (schedule && !cron && old.interval) rule.interval = old.interval;
    else delete rule.interval;
    return rule;
};
