import { beforeEach, describe, expect, it, vi } from 'vitest';
import { Refusal, send, upload } from './api';
import { sendWith } from './attach';

vi.mock('./api', () => ({
  Refusal: class extends Error {},
  send: vi.fn(),
  upload: vi.fn(async (_: string, file: File) => `[Received file: received/${file.name} (1 KB)]`),
}));

vi.stubGlobal(
  'FileReader',
  class {
    result = '';
    onload = () => {};
    readAsDataURL() {
      this.result = 'data:image/png;base64,AAAA';
      queueMicrotask(() => this.onload());
    }
  },
);

const picture = new File(['x'], 'dot.png', { type: 'image/png' });
const note = new File(['x'], 'a.txt', { type: 'text/plain' });

const kept = (name: string) => `[Received file: received/${name} (1 KB)]`;
const image = { mediaType: 'image/png', data: 'AAAA' };

describe('sending with files', () => {
  beforeEach(() => vi.clearAllMocks());

  it('keeps every file, and sends pictures with the message too', async () => {
    await sendWith('c', 'look', [picture, note]);

    expect(upload).toHaveBeenCalledTimes(2);
    expect(send).toHaveBeenCalledExactlyOnceWith('c', `look\n\n${kept('dot.png')}\n${kept('a.txt')}`, [image], undefined);
  });

  it('leaves the pictures as files alone when the model cannot be sent them', async () => {
    vi.mocked(send).mockRejectedValueOnce(new Refusal('no pictures'));

    await sendWith('c', 'look', [picture]);

    expect(send).toHaveBeenLastCalledWith('c', `look\n\n${kept('dot.png')}`, undefined, undefined);
    expect(upload).toHaveBeenCalledOnce();
  });

  it('does not send the message again when it could not be sent at all', async () => {
    vi.mocked(send).mockRejectedValueOnce(new TypeError('offline'));

    await expect(sendWith('c', 'look', [picture])).rejects.toThrow('offline');

    expect(send).toHaveBeenCalledOnce();
  });

  it('keeps more pictures than a message can carry as files', async () => {
    await sendWith('c', '', Array.from({ length: 9 }, () => new File(['x'], 'dot.png', { type: 'image/png' })));

    expect(upload).toHaveBeenCalledTimes(9);
    expect(vi.mocked(send).mock.calls[0]![2]).toHaveLength(8);
  });

  it('sends the model chosen for a picture along, whether or not the message carries one', async () => {
    await sendWith('c', 'draw', [], 'openrouter:vendor/painter');
    vi.mocked(send).mockRejectedValueOnce(new Refusal('no pictures'));
    await sendWith('c', 'look', [picture], 'openrouter:vendor/painter');

    expect(vi.mocked(send).mock.calls.map(call => call[3])).toEqual(Array(3).fill('openrouter:vendor/painter'));
  });

  it('still sends a picture that the chat has nowhere to keep, but not another file', async () => {
    vi.mocked(upload).mockRejectedValue(new Refusal('no folder'));

    await sendWith('c', 'look', [picture]);
    await expect(sendWith('c', 'look', [note])).rejects.toThrow('no folder');

    expect(send).toHaveBeenCalledExactlyOnceWith('c', 'look', [image], undefined);
  });

  it('says why when a picture can be neither kept nor sent', async () => {
    vi.mocked(upload).mockRejectedValueOnce(new Refusal('no folder'));
    vi.mocked(send).mockRejectedValueOnce(new Refusal('no pictures'));

    await expect(sendWith('c', 'look', [picture])).rejects.toThrow('no pictures');

    expect(send).toHaveBeenCalledOnce();
  });
});
