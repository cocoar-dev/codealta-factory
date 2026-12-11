import * as run from 'run';
import * as cli from 'cli';

// Puts the tour the person approved above the notes the release run generated: the tour, then how to install, then
// the generated list folded under "All changes". A release without a tour keeps its generated notes. No model.
// Runs in /bin/sh: the text goes to gh through a file.
const version = run.Inputs.version;
const tour = String(run.Outputs.notes?.tour ?? '').trim();

async function set() {
    const read = await cli.Run(`gh release view "v${version}" --json body -q .body`);
    if (read.exitCode !== 0) return { port: 'fail', output: { summary: `The release v${version} could not be read: ${read.stderr.trim()}` } };
    const body = read.stdout.trim();
    // Run again after it was set: the tour is there already.
    if (body.includes('<summary><b>All changes</b></summary>')) return { port: 'set', output: { summary: `The tour is above the notes of v${version} already.` } };
    const at = body.indexOf('# Changes');
    if (at < 0) return { port: 'fail', output: { summary: `The notes of v${version} have no "# Changes": they are not the generated ones, and are left as they are.` } };
    const install = body.slice(0, at).trim();
    const changes = body.slice(at + '# Changes'.length).trim();
    const notes = [tour, install, `<details>\n<summary><b>All changes</b></summary>\n\n${changes}\n\n</details>`].filter(part => part.length > 0).join('\n\n');
    const mark = 'FACTORY_NOTES_' + run.Id;
    if (notes.includes(mark)) return { port: 'fail', output: { summary: 'The notes hold the mark that ends them in the file: nothing was changed.' } };
    const written = await cli.Run(`set -e\nfile=$(mktemp)\ncat > "$file" <<'${mark}'\n${notes}\n${mark}\ngh release edit "v${version}" --notes-file "$file"\nrm -f "$file"`);
    return written.exitCode === 0
        ? { port: 'set', output: { summary: `The tour is above the notes of v${version}.`, release: written.stdout.trim() } }
        : { port: 'fail', output: { summary: `The notes of v${version} could not be written: ${written.stderr.trim()}` } };
}

export const result = tour.length === 0
    ? { port: 'none', output: { summary: `v${version} has no tour: its release keeps the generated notes.` } }
    : await set();
