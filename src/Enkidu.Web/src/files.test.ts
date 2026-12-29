import { describe, expect, it } from 'vitest';
import { compose, received, sentIn, sizeOf, typeOf, viewOf } from './files';

const id = '0123456789abcdef0123456789abcdef';

describe('files', () => {
  it('finds each file a result names, and nothing in other text', () => {
    const result = `Sent a to the user's phone.\n[file: ${id}, 2048 bytes, report [final].pdf]\n\nand [file: ${id}, 1 bytes, x] in a sentence`;

    expect(sentIn(result)).toEqual([{ id, size: 2048, name: 'report [final].pdf' }]);
  });

  it('shows a message as its words and the names of what went with it', () => {
    const notes = ['[Received file: received/a.pdf (3 KB)]', '[Received file: received/b (1).txt (1 KB)]'];

    expect(received(compose('look at these\nplease', notes))).toEqual({ text: 'look at these\nplease', files: ['a.pdf', 'b (1).txt'] });
    expect(received(compose('', notes))).toEqual({ text: '', files: ['a.pdf', 'b (1).txt'] });
    expect(received('no file here')).toEqual({ text: 'no file here', files: [] });
  });

  it('does not name again a picture that the message shows', () => {
    const notes = ['[Received file: received/a.png (3 KB)]', '[Received file: received/b.txt (1 KB)]', '[Received file: received/c.jpg (1 KB)]'];

    expect(received(compose('look', notes), 1).files).toEqual(['b.txt', 'c.jpg']);
    expect(received(compose('', notes), 2)).toEqual({ text: '', files: ['b.txt'] });
  });

  it('knows by its name what a file can be shown as', () => {
    const names = ['a.PNG', 'b.svg', 'c.pdf', 'd.md', 'e.csv', 'f.log', 'g.zip', 'page.html', 'noending'];

    expect(names.map(viewOf)).toEqual(['picture', 'picture', 'pdf', 'markdown', 'csv', 'text', undefined, undefined, undefined]);
  });

  it('says sizes and types as a person and a phone expect', () => {
    expect([sizeOf(1), sizeOf(20_000), sizeOf(3_500_000)]).toEqual(['1 KB', '20 KB', '3.3 MB']);
    expect([typeOf('A.PDF'), typeOf('photo.jpeg'), typeOf('page.html'), typeOf('noending')]).toEqual([
      'application/pdf',
      'image/jpeg',
      undefined,
      undefined,
    ]);
  });
});
