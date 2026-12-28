import { describe, expect, it } from 'vitest';
import { documentChange, documentPath, insideFiles } from './libraryFields';

describe('documentPath', () => {
  it('is read as the service reads it', () => {
    expect(documentPath(' /career\\cv.md ')).toBe('career/cv');
  });
});

describe('documentChange', () => {
  const before = { description: 'My CV.', text: '\n# CV\n' };

  it('sends nothing for a form left as the document is', () => {
    expect(documentChange({ description: 'My CV.', text: '# CV' }, before)).toBeNull();
  });

  it('sends only what differs, and all of a new one', () => {
    expect(documentChange({ description: 'My CV.', text: '# CV\n\nMore.' }, before)).toEqual({ text: '# CV\n\nMore.' });
    expect(documentChange({ description: 'My CV.', text: '# CV' }, null)).toEqual({ description: 'My CV.', text: '# CV' });
  });
});

describe('insideFiles', () => {
  it('takes off the files folder, that of a space too', () => {
    expect(insideFiles('files/trips/notes.pdf')).toBe('trips/notes.pdf');
    expect(insideFiles('spaces/work/files/files/cv.pdf')).toBe('files/cv.pdf');
  });
});
