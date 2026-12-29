export interface Point {
  x: number;
  y: number;
}

interface Size {
  width: number;
  height: number;
}

// Kept between a menu and the screen's edges.
const edge = 8;
// Between a menu and what is lifted above the page beside it.
const gap = 6;

/** Where a menu stands: at the press, kept on the screen, and clear of what is lifted. */
export function menuPlace(press: Point, menu: Size, screen: Size, lifted?: { top: number; bottom: number }) {
  const fits = (top: number) => top + menu.height + edge <= screen.height;
  const wanted = lifted
    ? fits(lifted.bottom + gap)
      ? lifted.bottom + gap
      : lifted.top - gap - menu.height
    : fits(press.y)
      ? press.y
      : press.y - menu.height;
  const within = (at: number, room: number) => Math.max(edge, Math.min(at, room - edge));
  return { left: within(press.x, screen.width - menu.width), top: within(wanted, screen.height - menu.height) };
}
