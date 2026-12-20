import * as fs from 'node:fs';
import * as path from 'node:path';

/** The environment a command name is looked up in. */
export interface CommandEnvironment {
    readonly platform: NodeJS.Platform;
    readonly pathVariable: string | undefined;
    readonly pathExtensions: string | undefined;
    readonly isFile: (candidate: string) => boolean;
}

export function currentEnvironment(): CommandEnvironment {
    return {
        platform: process.platform,
        pathVariable: process.env.PATH,
        pathExtensions: process.env.PATHEXT,
        isFile: candidate => {
            try {
                return fs.statSync(candidate).isFile();
            } catch {
                return false;
            }
        },
    };
}

/**
 * Finds the executable a configured server command runs: a path is taken as it is, a bare name is searched on
 * `PATH` (with the `PATHEXT` extensions on Windows). Returns undefined when nothing runnable is found.
 */
export function resolveCommand(command: string, environment: CommandEnvironment): string | undefined {
    const trimmed = command.trim();
    if (trimmed.length === 0) {
        return undefined;
    }

    const extensions = environment.platform === 'win32'
        ? ['', ...(environment.pathExtensions ?? '.COM;.EXE;.BAT;.CMD').split(';').filter(extension => extension.length > 0)]
        : [''];
    const pathApi = environment.platform === 'win32' ? path.win32 : path.posix;
    const candidates = (base: string) => extensions.map(extension => base + extension);

    if (trimmed.includes('/') || trimmed.includes('\\')) {
        return candidates(trimmed).find(environment.isFile);
    }

    const folders = (environment.pathVariable ?? '').split(pathApi.delimiter).filter(folder => folder.length > 0);
    for (const folder of folders) {
        const found = candidates(pathApi.join(folder, trimmed)).find(environment.isFile);
        if (found !== undefined) {
            return found;
        }
    }

    return undefined;
}
