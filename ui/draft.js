// Merge remote draft changes into the editor. Nodes and connections have stable
// identities, so moving a node locally can coexist with an accepted prompt.
const same = (a,b) => JSON.stringify(a) === JSON.stringify(b);
const object = value => value !== null && typeof value === "object" && !Array.isArray(value);

export function mergeDraft(base, local, remote, preferRemote=false) {
    const conflicts = [];
    function merge(before, mine, theirs, path) {
        if (same(mine, before) || same(mine, theirs)) return theirs;
        if (same(theirs, before)) return mine;
        if (object(before) && object(mine) && object(theirs)) {
            const result = {};
            for (const key of new Set([...Object.keys(theirs),...Object.keys(mine),...Object.keys(before)])) {
                const value = merge(before[key],mine[key],theirs[key],path ? path+"."+key : key);
                if (value !== undefined) result[key] = value;
            }
            return result;
        }
        if ((path === "nodes" || path === "edges") && [before,mine,theirs].every(Array.isArray)) {
            const key = path === "nodes" ? n=>n.id : e=>JSON.stringify([e.from,e.port]);
            const [b,m,t] = [before,mine,theirs].map(items=>new Map(items.map(item=>[key(item),item])));
            return [...new Set([...t.keys(),...m.keys()])]
                .map(id=>merge(b.get(id),m.get(id),t.get(id),path+"["+id+"]"))
                .filter(item=>item !== undefined);
        }
        conflicts.push(path);
        return preferRemote ? theirs : mine;
    }
    const graph = merge(base,local,remote,"");
    return {graph, conflicts};
}

export function receiveDraft(editor, snapshot, submitted) {
    const {graph, draftVersion:version} = snapshot;
    if (!editor) return {graph, base:graph, version};
    if (!submitted && editor.version === version && !editor.conflicts) return editor;
    if (!submitted && editor.remoteVersion === version) return editor;
    const merged = mergeDraft(submitted || editor.base, editor.graph, graph);
    if (merged.conflicts.length)
        return {...editor, base:submitted || editor.base, remote:graph, remoteVersion:version, conflicts:merged.conflicts};
    return {graph:merged.graph, base:graph, version};
}

export function resolveDraft(editor, preferRemote) {
    const {graph} = mergeDraft(editor.base,editor.graph,editor.remote,preferRemote);
    return {graph, base:editor.remote, version:editor.remoteVersion};
}
