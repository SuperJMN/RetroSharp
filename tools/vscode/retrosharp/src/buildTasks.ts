import * as path from 'node:path';

/** What a `retrosharp` task in `tasks.json` names: the project manifest or source to build, and optionally one target. */
export interface BuildTaskDefinition {
    readonly type: 'retrosharp';
    readonly project: string;
    readonly target?: string;
}

/** A build the extension offers: its label in the task list, its definition and the CLI arguments that run it. */
export interface BuildTaskSpec {
    readonly label: string;
    readonly definition: BuildTaskDefinition;
    readonly args: string[];
    readonly cwd: string;
}

/** A RetroSharp project found in the workspace: its manifest and the targets the manifest declares. */
export interface ProjectManifest {
    readonly path: string;
    readonly targets: readonly string[];
}

/** The targets a manifest declares, or none when its text is not a manifest the CLI would read. */
export function declaredTargets(manifestText: string): string[] {
    try {
        const manifest = JSON.parse(manifestText) as { targets?: unknown };
        return Array.isArray(manifest.targets)
            ? manifest.targets.filter((target): target is string => typeof target === 'string' && target.length > 0)
            : [];
    } catch {
        return [];
    }
}

/**
 * The builds of each project: all its targets at once, then each target on its own when it declares more than one.
 * Labels name the project by its folder relative to the workspace, so two projects stay apart.
 */
export function projectBuildTasks(projects: readonly ProjectManifest[], workspaceRoot: string): BuildTaskSpec[] {
    return projects.flatMap(project => {
        const name = projectName(project.path, workspaceRoot);
        const cwd = path.dirname(project.path);
        const manifest = path.basename(project.path);
        const all: BuildTaskSpec = {
            label: `build ${name}`,
            definition: { type: 'retrosharp', project: project.path },
            args: [manifest],
            cwd,
        };
        const perTarget = project.targets.length > 1
            ? project.targets.map(target => ({
                label: `build ${name} (${target})`,
                definition: { type: 'retrosharp' as const, project: project.path, target },
                args: ['--target', target, manifest],
                cwd,
            }))
            : [];
        return [all, ...perTarget];
    });
}

/** The CLI arguments and folder of a task written in `tasks.json`. */
export function taskInvocation(definition: BuildTaskDefinition): { args: string[]; cwd: string } {
    const target = definition.target === undefined ? [] : ['--target', definition.target];
    return { args: [...target, path.basename(definition.project)], cwd: path.dirname(definition.project) };
}

/** The project's folder relative to the workspace, followed by the manifest's name when it differs from the folder's. */
function projectName(manifestPath: string, workspaceRoot: string): string {
    const folder = path.relative(workspaceRoot, path.dirname(manifestPath));
    const manifest = path.basename(manifestPath);
    const stem = manifest === 'retrosharp.json' ? '' : manifest.replace(/\.retrosharp\.json$/, '');
    const named = stem === path.basename(path.dirname(manifestPath)) ? '' : stem;
    const parts = [folder, named].filter(part => part.length > 0);
    return parts.length === 0 ? path.basename(workspaceRoot) : parts.join('/').split(path.sep).join('/');
}
