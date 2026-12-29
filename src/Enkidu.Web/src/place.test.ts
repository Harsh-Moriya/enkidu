import { describe, expect, it } from 'vitest';
import { menuPlace } from './place';

const screen = { width: 360, height: 740 };
const menu = { width: 212, height: 160 };

describe('a menu', () => {
  it('stands at the press', () => {
    expect(menuPlace({ x: 60, y: 200 }, menu, screen)).toEqual({ left: 60, top: 200 });
  });

  it('is kept on the screen at its right and bottom edges', () => {
    expect(menuPlace({ x: 350, y: 720 }, menu, screen)).toEqual({ left: 140, top: 560 });
  });

  it('stands under what is lifted, or over it where there is no room', () => {
    expect(menuPlace({ x: 60, y: 120 }, menu, screen, { top: 100, bottom: 164 })).toEqual({ left: 60, top: 170 });
    expect(menuPlace({ x: 60, y: 660 }, menu, screen, { top: 640, bottom: 704 })).toEqual({ left: 60, top: 474 });
  });
});
