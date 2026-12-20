import * as path from 'node:path';

/** The targets a RetroSharp ROM can be built for. */
export const targets = ['gb', 'nes', 'sms', 'gg'] as const;

export type Target = typeof targets[number];

/** What a `retrosharp` launch configuration names: the project or source to build, and the target to run. */
export interface LaunchConfiguration {
    readonly project: string;
    readonly target: string;
    /** An emulator command that replaces the one configured for the target. */
    readonly emulator?: string;
}

/**
 * Emulators commonly installed with a command on `PATH`, per target, in the order they are tried. Each takes the ROM
 * as its only argument.
 */
export const knownEmulators: Readonly<Record<Target, readonly string[]>> = {
    gb: ['mgba-qt', 'mgba', 'sameboy', 'SameBoy', 'ares', 'mednafen'],
    nes: ['mesen', 'Mesen', 'fceux', 'nestopia', 'ares', 'mednafen'],
    sms: ['ares', 'mednafen', 'emulicious', 'Emulicious'],
    gg: ['ares', 'mednafen', 'emulicious', 'Emulicious'],
};

/** The ROM a build reported writing, as the CLI words it: `Wrote <machine> ROM: <path>`, relative to its folder. */
export function writtenRom(buildOutput: string, cwd: string): string | undefined {
    const written = buildOutput.split(/\r?\n/)
        .map(line => /^Wrote .+ ROM: (.+)$/.exec(line.trim())?.[1])
        .filter((rom): rom is string => rom !== undefined);
    const rom = written[written.length - 1];
    return rom === undefined ? undefined : path.resolve(cwd, rom);
}

/**
 * Splits an emulator command line into the program and its arguments, honouring double quotes, and puts the ROM where
 * `${rom}` stands, or last when the command does not mention it.
 */
export function emulatorInvocation(commandLine: string, rom: string): { command: string; args: string[] } | undefined {
    const words = splitCommandLine(commandLine);
    if (words.length === 0) {
        return undefined;
    }

    const mentionsRom = words.some(word => word.includes('${rom}'));
    const args = words.slice(1).map(word => word.split('${rom}').join(rom));
    return { command: words[0], args: mentionsRom ? args : [...args, rom] };
}

/**
 * The command that opens a file with the application the operating system associates with it, as a double click does.
 * It reports failure through its exit code when no application is associated (`xdg-open`, `open`).
 */
export function systemOpener(platform: NodeJS.Platform, file: string): { command: string; args: string[] } {
    switch (platform) {
        case 'win32':
            return { command: 'cmd.exe', args: ['/d', '/s', '/c', `start "" "${file}"`] };
        case 'darwin':
            return { command: 'open', args: [file] };
        default:
            return { command: 'xdg-open', args: [file] };
    }
}

/** The first known emulator for the target that `isAvailable` finds. */
export function detectEmulator(target: string, isAvailable: (command: string) => boolean): string | undefined {
    const candidates = (knownEmulators as Record<string, readonly string[] | undefined>)[target] ?? [];
    return candidates.find(isAvailable);
}

function splitCommandLine(commandLine: string): string[] {
    const words: string[] = [];
    let current = '';
    let quoted = false;
    let started = false;
    for (const character of commandLine.trim()) {
        if (character === '"') {
            quoted = !quoted;
            started = true;
        } else if (/\s/.test(character) && !quoted) {
            if (started) {
                words.push(current);
                current = '';
                started = false;
            }
        } else {
            current += character;
            started = true;
        }
    }

    if (started) {
        words.push(current);
    }

    return words;
}
