import * as assert from 'node:assert/strict';
import * as path from 'node:path';
import { test } from 'node:test';
import { declaredTargets, projectBuildTasks, taskInvocation } from '../../src/buildTasks';

const root = path.resolve('/work');

test('a project with several targets builds all of them and each one alone', () => {
    const tasks = projectBuildTasks([{ path: path.join(root, 'shooter', 'game.retrosharp.json'), targets: ['gb', 'nes'] }], root);

    assert.deepEqual(tasks.map(task => [task.label, task.args]), [
        ['build shooter/game', ['game.retrosharp.json']],
        ['build shooter/game (gb)', ['--target', 'gb', 'game.retrosharp.json']],
        ['build shooter/game (nes)', ['--target', 'nes', 'game.retrosharp.json']],
    ]);
    assert.equal(tasks[0].cwd, path.join(root, 'shooter'));
    assert.deepEqual(tasks[2].definition, { type: 'retrosharp', project: path.join(root, 'shooter', 'game.retrosharp.json'), target: 'nes' });
});

test('a project with one target offers only its build, named by its folder unless the manifest is named otherwise', () => {
    const tasks = projectBuildTasks([
        { path: path.join(root, 'retrosharp.json'), targets: ['gb'] },
        { path: path.join(root, 'runner', 'runner.retrosharp.json'), targets: ['gb'] },
        { path: path.join(root, 'title.retrosharp.json'), targets: ['nes'] },
    ], root);

    assert.deepEqual(tasks.map(task => task.label), ['build work', 'build runner', 'build title']);
});

test('the targets come from the manifest, and an unreadable manifest declares none', () => {
    assert.deepEqual(declaredTargets('{ "targets": ["gb", "sms", 3], "sources": [] }'), ['gb', 'sms']);
    assert.deepEqual(declaredTargets('{ "targets": '), []);
    assert.deepEqual(declaredTargets('{ "sources": [] }'), []);
});

test('a task from tasks.json runs the CLI next to its project, with its target when it names one', () => {
    const project = path.join(root, 'game', 'game.retrosharp.json');

    assert.deepEqual(taskInvocation({ type: 'retrosharp', project, target: 'sms' }),
        { args: ['--target', 'sms', 'game.retrosharp.json'], cwd: path.join(root, 'game') });
    assert.deepEqual(taskInvocation({ type: 'retrosharp', project: path.join(root, 'sketch.rcs') }),
        { args: ['sketch.rcs'], cwd: root });
});
