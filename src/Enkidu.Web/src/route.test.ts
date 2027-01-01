import { describe, expect, it } from 'vitest';
import { parseRoute } from './route';

describe('the address', () => {
  it.each([
    ['#/tasks', { view: 'tasks' }],
    ['#/tasks/new', { view: 'taskForm', id: null }],
    ['#/task/abc', { view: 'task', id: 'abc' }],
    ['#/task/abc/edit', { view: 'taskForm', id: 'abc' }],
    ['#/task/abc/runs', { view: 'taskRuns', id: 'abc' }],
    ['#/space/abc/chats', { view: 'spaceChats', id: 'abc' }],
    ['#/space/abc/tasks', { view: 'spaceTasks', id: 'abc' }],
    ['#/chat/abc', { view: 'chat', id: 'abc' }],
    ['#/chat/abc/files', { view: 'chatFiles', id: 'abc' }],
    ['#/removed', { view: 'removed' }],
    ['#/task', { view: 'today' }],
    ['#/memory', { view: 'memory' }],
    ['#/permissions', { view: 'permissions', place: '' }],
    ['#/permissions?space=work&agent=clerk', { view: 'permissions', place: 'space=work&agent=clerk' }],
    ['#/memory/edit?target=user', { view: 'memoryFile', target: 'user', space: null, agent: null }],
    ['#/memory/edit?target=agent&space=work&agent=writer', { view: 'memoryFile', target: 'agent', space: 'work', agent: 'writer' }],
    ['#/memory/edit', { view: 'memory' }],
    ['#/connections/new', { view: 'connection', name: null, space: null }],
    ['#/connection/github?space=work', { view: 'connection', name: 'github', space: 'work' }],
    ['#/tools/new', { view: 'tool', name: null, space: null }],
    ['#/tool/count', { view: 'tool', name: 'count', space: null }],
    ['#/tooldraft?folder=%2Fhome%2Fme%2Ffiles%2Fchat%2Fnotify', { view: 'toolDraft', folder: '/home/me/files/chat/notify' }],
    ['#/tooldraft', { view: 'today' }],
  ])('%s', (hash, route) => expect(parseRoute(hash)).toEqual(route));
});
