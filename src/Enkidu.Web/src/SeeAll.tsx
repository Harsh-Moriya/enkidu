import { Icon } from './Icon';

/** How many of a list stand in a screen that holds other things too. */
export const few = 5;

/** The last row of such a list, which opens all of it. */
export const SeeAll = ({ to, children }: { to: string; children: string }) => (
  <a className="row all" href={to}>
    <span>{children}</span>
    <Icon name="next" />
  </a>
);
