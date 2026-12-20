import * as cp from 'node:child_process';
import * as fs from 'node:fs';
import * as path from 'node:path';
import { Readable } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { ReleaseAsset, standaloneCli, versionOfTag } from './cliInstall';

/** The latest release of the RetroSharp repository, from the GitHub API. */
export const latestReleaseUrl = 'https://api.github.com/repos/SuperJMN/RetroSharp/releases/latest';

export interface Release {
    readonly version: string;
    readonly assets: readonly ReleaseAsset[];
}

/** Reads a release as the GitHub API describes it. */
export async function fetchRelease(url: string): Promise<Release> {
    const response = await fetch(url, { headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'retrosharp-vscode' } });
    if (!response.ok) {
        throw new Error(`${url} answered ${response.status} ${response.statusText}.`);
    }

    const release = await response.json() as { tag_name: string; assets: { name: string; browser_download_url: string }[] };
    return {
        version: versionOfTag(release.tag_name),
        assets: release.assets.map(asset => ({ name: asset.name, url: asset.browser_download_url })),
    };
}

/**
 * Installs the standalone CLI of a release into `storage/cli/<version>` and returns its path. On Linux the AppImage is
 * extracted once, so the CLI runs without FUSE and without unpacking itself on every start; on Windows the EXE is the CLI.
 */
export async function installStandalone(
    asset: ReleaseAsset,
    version: string,
    storage: string,
    platform: NodeJS.Platform,
    progress: (received: number, total: number | undefined) => void = () => undefined): Promise<string> {
    const folder = path.join(storage, 'cli', version);
    fs.rmSync(folder, { recursive: true, force: true });
    fs.mkdirSync(folder, { recursive: true });
    const downloaded = path.join(folder, platform === 'win32' ? 'retrosharp.exe' : asset.name);
    await download(asset.url, downloaded, progress);

    if (platform !== 'win32') {
        fs.chmodSync(downloaded, 0o755);
        await run(downloaded, ['--appimage-extract'], folder);
        fs.rmSync(downloaded, { force: true });
    }

    const cli = standaloneCli(storage, version, platform);
    if (!fs.existsSync(cli)) {
        throw new Error(`${asset.name} did not contain the RetroSharp CLI.`);
    }

    return cli;
}

/** The newest standalone version installed in `storage`, if any. */
export function installedStandaloneVersions(storage: string): string[] {
    try {
        return fs.readdirSync(path.join(storage, 'cli'))
            .sort((left, right) => left.localeCompare(right, undefined, { numeric: true }))
            .reverse();
    } catch {
        return [];
    }
}

async function download(url: string, file: string, progress: (received: number, total: number | undefined) => void): Promise<void> {
    const response = await fetch(url, { headers: { 'User-Agent': 'retrosharp-vscode' } });
    if (!response.ok || response.body === null) {
        throw new Error(`Downloading ${url} answered ${response.status} ${response.statusText}.`);
    }

    const length = Number(response.headers.get('content-length'));
    const total = Number.isFinite(length) && length > 0 ? length : undefined;
    let received = 0;
    const body = Readable.fromWeb(response.body as import('node:stream/web').ReadableStream<Uint8Array>);
    body.on('data', (chunk: Buffer) => {
        received += chunk.length;
        progress(received, total);
    });
    await pipeline(body, fs.createWriteStream(file));
}

function run(command: string, args: string[], cwd: string): Promise<void> {
    return new Promise((resolve, reject) => {
        const process = cp.spawn(command, args, { cwd, stdio: 'ignore' });
        process.on('error', reject);
        process.on('exit', code => code === 0 ? resolve() : reject(new Error(`${path.basename(command)} ${args.join(' ')} exited with ${code}.`)));
    });
}
