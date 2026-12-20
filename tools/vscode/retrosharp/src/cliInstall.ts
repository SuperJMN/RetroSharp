import * as path from 'node:path';

/** How the CLI gets installed or updated. */
export type InstallRoute =
    /** `dotnet tool install|update --global RetroSharp.Tool`, for a machine with .NET. */
    | 'dotnet-tool'
    /** The standalone CLI of a GitHub release, in the extension's own storage. */
    | 'standalone'
    /** Neither: the user follows the install guide. */
    | 'manual';

/** A file attached to a GitHub release. */
export interface ReleaseAsset {
    readonly name: string;
    readonly url: string;
}

/** The standalone build for the platform among a release's assets: the AppImage on Linux, the EXE on Windows. */
export function standaloneAsset(assets: readonly ReleaseAsset[], platform: NodeJS.Platform, arch: string): ReleaseAsset | undefined {
    const pattern = platform === 'linux' && arch === 'x64' ? /-x86_64\.AppImage$/
        : platform === 'linux' && arch === 'arm64' ? /-aarch64\.AppImage$/
            : platform === 'win32' && arch === 'x64' ? /-windows-x86_64\.exe$/
                : platform === 'win32' && arch === 'arm64' ? /-windows-arm64\.exe$/
                    : undefined;
    return pattern === undefined ? undefined : assets.find(asset => pattern.test(asset.name));
}

/** How to install where nothing is installed yet: .NET's tool when .NET is there, else the standalone build. */
export function installRoute(platform: NodeJS.Platform, arch: string, hasDotnet: boolean): InstallRoute {
    if (hasDotnet) {
        return 'dotnet-tool';
    }

    return (platform === 'linux' || platform === 'win32') && (arch === 'x64' || arch === 'arm64') ? 'standalone' : 'manual';
}

/** How to update the CLI at `cli`: the way it was installed, judged by where it lives. */
export function updateRoute(cli: string, home: string, storage: string): InstallRoute {
    if (isInside(cli, path.join(home, '.dotnet', 'tools'))) {
        return 'dotnet-tool';
    }

    return isInside(cli, storage) ? 'standalone' : 'manual';
}

/** Where .NET's global tool puts the CLI, whether or not that folder is on `PATH`. */
export function dotnetToolCli(home: string, platform: NodeJS.Platform): string {
    return path.join(home, '.dotnet', 'tools', platform === 'win32' ? 'retrosharp.exe' : 'retrosharp');
}

/** The CLI of a standalone version installed in `storage`: the extracted AppImage on Linux, the EXE on Windows. */
export function standaloneCli(storage: string, version: string, platform: NodeJS.Platform): string {
    return platform === 'win32'
        ? path.join(storage, 'cli', version, 'retrosharp.exe')
        : path.join(storage, 'cli', version, 'squashfs-root', 'usr', 'bin', 'retrosharp');
}

/** The release version a tag names: `v0.0.777` is `0.0.777`. */
export function versionOfTag(tag: string): string {
    return tag.startsWith('v') ? tag.slice(1) : tag;
}

/** The templates `retrosharp templates list` prints, one `name - description` per line. */
export function parseTemplates(output: string): { name: string; description: string }[] {
    return output.split(/\r?\n/)
        .map(line => /^\s*(\S+)\s+-\s+(.*)$/.exec(line))
        .filter((match): match is RegExpExecArray => match !== null)
        .map(match => ({ name: match[1], description: match[2].trim() }));
}

function isInside(file: string, folder: string): boolean {
    const relative = path.relative(folder, file);
    return relative.length > 0 && !relative.startsWith('..') && !path.isAbsolute(relative);
}
