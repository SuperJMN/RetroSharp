import * as assert from 'node:assert/strict';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import * as vscode from 'vscode';

// Runs inside VS Code against the `retrosharp` command on PATH (see README.md).
const workspace = path.resolve(__dirname, '../../../test/fixtures/workspace');

async function open(relativePath: string): Promise<vscode.TextDocument> {
    const document = await vscode.workspace.openTextDocument(path.join(workspace, relativePath));
    await vscode.window.showTextDocument(document);
    return document;
}

async function waitFor<T>(description: string, probe: () => T | undefined | Promise<T | undefined>): Promise<T> {
    const deadline = Date.now() + 60000;
    while (Date.now() < deadline) {
        const value = await probe();
        if (value !== undefined) {
            return value;
        }

        await new Promise(resolve => setTimeout(resolve, 250));
    }

    throw new Error(`Timed out waiting for ${description}.`);
}

/** The document as RetroSharp. */
async function openAsRetroSharp(relativePath: string): Promise<vscode.TextDocument> {
    return open(relativePath);
}

function positionOf(document: vscode.TextDocument, text: string, occurrence = 0): vscode.Position {
    let offset = -1;
    for (let index = 0; index <= occurrence; index++) {
        offset = document.getText().indexOf(text, offset + 1);
    }

    assert.notEqual(offset, -1, `'${text}' is in ${document.fileName}`);
    return document.positionAt(offset + 1);
}

/** The position right after `text`, where a cursor that has just typed it stands. */
function positionAfter(document: vscode.TextDocument, text: string): vscode.Position {
    const offset = document.getText().indexOf(text);
    assert.notEqual(offset, -1, `'${text}' is in ${document.fileName}`);
    return document.positionAt(offset + text.length);
}

async function definitionsAt(document: vscode.TextDocument, text: string, occurrence = 0): Promise<vscode.Location[]> {
    const found = await waitFor(`a definition of '${text}'`, async () => {
        const locations = await vscode.commands.executeCommand<(vscode.Location | vscode.LocationLink)[]>(
            'vscode.executeDefinitionProvider', document.uri, positionOf(document, text, occurrence));
        return locations !== undefined && locations.length > 0 ? locations : undefined;
    });
    return found.map(location => 'targetUri' in location ? new vscode.Location(location.targetUri, location.targetRange) : location);
}

/** The line of `text` in a fixture file, counted from zero. */
async function lineIn(relativePath: string, text: string): Promise<number> {
    const document = await vscode.workspace.openTextDocument(path.join(workspace, relativePath));
    return positionOf(document, text).line;
}

function assertAt(locations: vscode.Location[], relativePath: string, line: number): void {
    const fileName = path.join(workspace, relativePath);
    assert.ok(
        locations.some(location => location.uri.fsPath === fileName && location.range.start.line === line),
        `${relativePath}:${line + 1} is in ${locations.map(location => `${location.uri.fsPath}:${location.range.start.line + 1}`).join(', ')}`);
}

suite('RetroSharp extension', () => {
    suiteSetup(async () => {
        await vscode.extensions.getExtension('SuperJMN.retrosharp')!.activate();
    });

    test('the CLI on PATH provides every feature the extension offers', async () => {
        const api = await vscode.extensions.getExtension<{ missingFeatures: readonly string[] | undefined }>('SuperJMN.retrosharp')!.activate();

        assert.deepEqual(api.missingFeatures, []);
    });

    test('a source of a project opens as RetroSharp', async () => {
        const document = await openAsRetroSharp('game/src/main.rcs');

        assert.equal(document.languageId, 'retrosharp');
    });

    test('a standalone source opens as RetroSharp', async () => {
        const document = await openAsRetroSharp('sketch/sketch.rcs');

        assert.equal(document.languageId, 'retrosharp');
    });

    test('the outline lists the declarations', async () => {
        const document = await openAsRetroSharp('game/src/main.rcs');

        const symbols = await waitFor('document symbols', async () => {
            const found = await vscode.commands.executeCommand<vscode.DocumentSymbol[]>('vscode.executeDocumentSymbolProvider', document.uri);
            return found !== undefined && found.length > 0 ? found : undefined;
        });

        const names = symbols.map(symbol => symbol.name);
        for (const expected of ['StartX', 'Player', 'Place', 'Main']) {
            assert.ok(names.includes(expected), `${expected} is in ${names.join(', ')}`);
        }
    });

    test('go to definition jumps to the declaration', async () => {
        const document = await openAsRetroSharp('game/src/main.rcs');

        const locations = await waitFor('a definition', async () => {
            const found = await vscode.commands.executeCommand<(vscode.Location | vscode.LocationLink)[]>(
                'vscode.executeDefinitionProvider', document.uri, positionOf(document, 'StartX', 1));
            return found !== undefined && found.length > 0 ? found : undefined;
        });

        const first = locations[0];
        const range = 'targetRange' in first ? first.targetRange : first.range;
        assert.equal(range.start.line, positionOf(document, 'StartX').line);
    });

    test('hover shows the comment above the declaration', async () => {
        const document = await openAsRetroSharp('game/src/main.rcs');

        const hovers = await waitFor('a hover', async () => {
            const found = await vscode.commands.executeCommand<vscode.Hover[]>('vscode.executeHoverProvider', document.uri, positionOf(document, 'StartX', 1));
            return found !== undefined && found.length > 0 ? found : undefined;
        });

        const text = hovers.flatMap(hover => hover.contents).map(content => typeof content === 'string' ? content : content.value).join('\n');
        assert.match(text, /Starting position of the player\./);
    });

    test('a compiler error appears on the name it quotes', async () => {
        const document = await openAsRetroSharp('broken/main.rcs');

        const diagnostic = await waitFor('the compiler diagnostic', () =>
            vscode.languages.getDiagnostics(document.uri).find(candidate => candidate.message.includes("'missing'")));

        assert.equal(diagnostic.range.start.line, positionOf(document, 'missing').line);
        assert.equal(diagnostic.severity, vscode.DiagnosticSeverity.Error);
    });

    test('a syntax error appears while typing', async () => {
        const document = await openAsRetroSharp('game/src/main.rcs');
        const edit = new vscode.WorkspaceEdit();
        edit.insert(document.uri, positionOf(document, 'while').translate(0, -1), 'u8 = ;\n    ');
        await vscode.workspace.applyEdit(edit);

        try {
            const diagnostic = await waitFor('the syntax diagnostic', () => vscode.languages.getDiagnostics(document.uri)[0]);

            assert.equal(diagnostic.range.start.line, positionOf(document, 'u8 = ;').line);
        } finally {
            await vscode.commands.executeCommand('workbench.action.files.revert');
        }
    });

    test('definitions cross into the other files of the project', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');

        assertAt(await definitionsAt(document, 'Player'), 'multi/src/player.rcs', await lineIn('multi/src/player.rcs', 'struct Player'));
        assertAt(await definitionsAt(document, 'Respawn'), 'multi/src/player.rcs', await lineIn('multi/src/player.rcs', 'void Respawn'));
        assertAt(await definitionsAt(document, 'lives'), 'multi/src/player.rcs', await lineIn('multi/src/player.rcs', 'u8 lives'));
    });

    test('definitions reach the source of a library on the project library paths', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');
        const clock = 'multi/lib/acme-clock/src/clock.rcs';

        assertAt(await definitionsAt(document, 'FramesPerSecond'), clock, await lineIn(clock, 'FramesPerSecond'));
        assertAt(await definitionsAt(document, 'Clock'), clock, await lineIn(clock, 'class Clock'));
    });

    test('hover shows the comment of a library member', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');

        const hovers = await waitFor('a hover', async () => {
            const found = await vscode.commands.executeCommand<vscode.Hover[]>('vscode.executeHoverProvider', document.uri, positionOf(document, 'FramesPerSecond'));
            return found !== undefined && found.length > 0 ? found : undefined;
        });

        const text = hovers.flatMap(hover => hover.contents).map(content => typeof content === 'string' ? content : content.value).join('\n');
        assert.match(text, /Frames in one second\./);
    });

    test('references of a declaration include its uses in other files', async () => {
        const declaring = await openAsRetroSharp('multi/src/player.rcs');

        const references = await waitFor('references', async () => {
            const found = await vscode.commands.executeCommand<vscode.Location[]>('vscode.executeReferenceProvider', declaring.uri, positionOf(declaring, 'Respawn'));
            return found !== undefined && found.length > 1 ? found : undefined;
        });

        assertAt(references, 'multi/src/main.rcs', await lineIn('multi/src/main.rcs', 'Respawn'));
    });

    test('completion after a dot offers the members of a value and of a library type', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');

        for (const [typed, expected] of [['player.', ['x', 'lives']], ['Clock.', ['FramesPerSecond']]] as const) {
            const labels = await waitFor(`completions after ${typed}`, async () => {
                const list = await vscode.commands.executeCommand<vscode.CompletionList>(
                    'vscode.executeCompletionItemProvider', document.uri, positionAfter(document, typed));
                const found = list?.items.map(item => typeof item.label === 'string' ? item.label : item.label.label) ?? [];
                return found.length > 0 ? found : undefined;
            });

            assert.deepEqual([...labels].sort(), [...expected].sort());
        }
    });

    test('signature help shows the parameters of the call under the cursor', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');

        const help = await waitFor('signature help', async () => {
            const found = await vscode.commands.executeCommand<vscode.SignatureHelp>(
                'vscode.executeSignatureHelpProvider', document.uri, positionAfter(document, 'Respawn('));
            return found !== undefined && found.signatures.length > 0 ? found : undefined;
        });

        const signature = help.signatures[help.activeSignature];
        assert.equal(signature.label, 'void Respawn(ref Player player)');
        assert.deepEqual(signature.parameters.map(parameter => parameter.label), [[13, 30]]);
    });

    test('semantic tokens colour names by the declaration they resolve to', async () => {
        const document = await openAsRetroSharp('multi/src/main.rcs');

        const legend = await vscode.commands.executeCommand<vscode.SemanticTokensLegend>('vscode.provideDocumentSemanticTokensLegend', document.uri);
        const tokens = await waitFor('semantic tokens', async () => {
            const found = await vscode.commands.executeCommand<vscode.SemanticTokens>('vscode.provideDocumentSemanticTokens', document.uri);
            return found !== undefined && found.data.length > 0 ? found : undefined;
        });

        const named = new Map<string, string>();
        let [line, column] = [0, 0];
        for (let index = 0; index < tokens.data.length; index += 5) {
            column = tokens.data[index] === 0 ? column + tokens.data[index + 1] : tokens.data[index + 1];
            line += tokens.data[index];
            const text = document.getText(new vscode.Range(line, column, line, column + tokens.data[index + 2]));
            const modifiers = legend.tokenModifiers.filter((_, bit) => (tokens.data[index + 4] & (1 << bit)) !== 0);
            named.set(text, [legend.tokenTypes[tokens.data[index + 3]], ...modifiers].join(' '));
        }

        assert.equal(named.get('Player'), 'struct');
        assert.equal(named.get('lives'), 'property');
        assert.equal(named.get('Clock'), 'class');
        assert.equal(named.get('FramesPerSecond'), 'method static');
        assert.equal(named.get('Respawn'), 'function');
    });

    test('a build task per project builds its ROM', async () => {
        const tasks = await vscode.tasks.fetchTasks({ type: 'retrosharp' });
        const labels = tasks.map(task => task.name);
        assert.ok(labels.includes('build game'), labels.join(', '));
        assert.ok(labels.includes('build multi'), labels.join(', '));

        const rom = path.join(workspace, 'game', 'game.gb');
        fs.rmSync(rom, { force: true });
        try {
            const build = tasks.find(task => task.name === 'build game')!;
            const ended = new Promise<number | undefined>(resolve => {
                const listener = vscode.tasks.onDidEndTaskProcess(event => {
                    if (event.execution.task.name === build.name) {
                        listener.dispose();
                        resolve(event.exitCode);
                    }
                });
            });
            await vscode.tasks.executeTask(build);

            assert.equal(await ended, 0);
            assert.ok(fs.existsSync(rom), `${rom} was written`);
        } finally {
            fs.rmSync(rom, { force: true });
        }
    });

    for (const target of ['gb', undefined]) {
        test(`run builds the project for ${target ?? 'its only declared target'} and opens the ROM in the emulator`, async () => {
            const rom = path.join(workspace, 'game', 'game.gb');
            const record = rom + '.ran';
            const emulator = path.resolve(__dirname, '../../../test/fixtures/fake-emulator.sh');
            fs.rmSync(rom, { force: true });
            fs.rmSync(record, { force: true });
            try {
                const ended = new Promise<void>(resolve => {
                    const listener = vscode.debug.onDidTerminateDebugSession(() => {
                        listener.dispose();
                        resolve();
                    });
                });
                const started = await vscode.debug.startDebugging(vscode.workspace.workspaceFolders![0], {
                    type: 'retrosharp',
                    request: 'launch',
                    name: 'Run game',
                    project: '${workspaceFolder}/game/game.retrosharp.json',
                    target,
                    emulator: `"${emulator}" -fullscreen \${rom}`,
                });
                assert.ok(started);
                await ended;

                assert.deepEqual(fs.readFileSync(record, 'utf8').trim().split('\n'), ['-fullscreen', rom]);
            } finally {
                fs.rmSync(rom, { force: true });
                fs.rmSync(record, { force: true });
            }
        });
    }

    test('the install, update and new game commands and the walkthrough are offered', async () => {
        const commands = await vscode.commands.getCommands(true);
        for (const command of ['retrosharp.installCli', 'retrosharp.updateCli', 'retrosharp.newGame']) {
            assert.ok(commands.includes(command), command);
        }

        const walkthroughs = vscode.extensions.getExtension('SuperJMN.retrosharp')!.packageJSON.contributes.walkthroughs;
        assert.deepEqual(walkthroughs[0].steps.map((step: { id: string }) => step.id), ['install', 'create', 'build', 'run']);
    });

    test('a new game is created from a template', async () => {
        const parent = fs.mkdtempSync(path.join(os.tmpdir(), 'retrosharp-new-game-'));
        try {
            const folder = await vscode.commands.executeCommand<string>('retrosharp.newGame', { template: 'minimal', name: 'Fresh', parent, open: false });

            assert.equal(folder, path.join(parent, 'Fresh'));
            assert.ok(fs.readdirSync(folder).some(file => file.endsWith('.retrosharp.json')), fs.readdirSync(folder).join(', '));
            assert.ok(fs.existsSync(path.join(folder, 'src', 'main.rcs')));
        } finally {
            fs.rmSync(parent, { recursive: true, force: true });
        }
    });

    test('without a configured emulator, run opens the ROM with the application the system associates with it', async function () {
        if (process.platform !== 'linux') {
            this.skip();
        }

        const rom = path.join(workspace, 'game', 'game.gb');
        const record = rom + '.opened';
        fs.rmSync(rom, { force: true });
        fs.rmSync(record, { force: true });
        try {
            const ended = new Promise<void>(resolve => {
                const listener = vscode.debug.onDidTerminateDebugSession(() => {
                    listener.dispose();
                    resolve();
                });
            });
            assert.ok(await vscode.debug.startDebugging(vscode.workspace.workspaceFolders![0], {
                type: 'retrosharp',
                request: 'launch',
                name: 'Run game',
                project: '${workspaceFolder}/game/game.retrosharp.json',
                target: 'gb',
            }));
            await ended;

            assert.equal(fs.readFileSync(record, 'utf8').trim(), rom);
        } finally {
            fs.rmSync(rom, { force: true });
            fs.rmSync(record, { force: true });
        }
    });

    test('workspace symbol search finds project and library declarations', async () => {
        await openAsRetroSharp('multi/src/main.rcs');

        for (const [query, file] of [['Respawn', 'multi/src/player.rcs'], ['FramesPerSecond', 'multi/lib/acme-clock/src/clock.rcs']]) {
            const symbols = await waitFor(`symbols for ${query}`, async () => {
                const found = await vscode.commands.executeCommand<vscode.SymbolInformation[]>('vscode.executeWorkspaceSymbolProvider', query);
                return found !== undefined && found.length > 0 ? found : undefined;
            });

            assert.ok(symbols.some(symbol => symbol.name === query && symbol.location.uri.fsPath === path.join(workspace, file)), `${query} in ${file}`);
        }
    });
});
