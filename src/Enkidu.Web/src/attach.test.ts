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

describe('sending with files', () => {
  beforeEach(() => vi.clearAllMocks());

  it('sends pictures with the message and keeps other files first', async () => {
    await sendWith('c', 'look', [picture, note]);

    expect(send).toHaveBeenCalledExactlyOnceWith('c', 'look\n\n[Received file: received/a.txt (1 KB)]', [{ mediaType: 'image/png', data: 'AAAA' }]);
    expect(upload).toHaveBeenCalledExactlyOnceWith('c', note);
  });

  it('keeps the pictures as files when the model cannot be sent them', async () => {
    vi.mocked(send).mockRejectedValueOnce(new Refusal('no pictures'));

    await sendWith('c', 'look', [picture]);

    expect(send).toHaveBeenLastCalledWith('c', 'look\n\n[Received file: received/dot.png (1 KB)]');
  });

  it('keeps nothing extra when the message could not be sent at all', async () => {
    vi.mocked(send).mockRejectedValueOnce(new TypeError('offline'));

    await expect(sendWith('c', 'look', [picture])).rejects.toThrow('offline');

    expect(upload).not.toHaveBeenCalled();
  });

  it('keeps more pictures than a message can carry as files', async () => {
    await sendWith('c', '', Array.from({ length: 9 }, () => new File(['x'], 'dot.png', { type: 'image/png' })));

    expect(vi.mocked(send).mock.calls[0]![2]).toHaveLength(8);
    expect(upload).toHaveBeenCalledOnce();
  });
});
