import ReactMarkdown, { type Components } from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { Snippet } from './Snippet';

// Made once: made at each render, every part is a new kind to React, which then draws it anew and loses what it holds.
const components: Components = {
  a: ({ href, children }) => (
    <a href={href} target="_blank" rel="noreferrer">
      {children}
    </a>
  ),
  img: ({ src, alt }) => (
    <a href={typeof src === 'string' ? src : undefined} target="_blank" rel="noreferrer">
      Picture: {alt || 'no description'}
    </a>
  ),
  pre: ({ children }) => <Snippet>{children}</Snippet>,
  // A wide table scrolls by itself instead of widening the screen.
  table: ({ children }) => (
    <div className="wide">
      <table>{children}</table>
    </div>
  ),
};

/** A reply as the model wrote it. Its HTML is not taken, and nothing in it is fetched: a picture is shown as a link. */
export function Markdown({ text }: { text: string }) {
  return (
    <ReactMarkdown remarkPlugins={[remarkGfm]} components={components}>
      {text}
    </ReactMarkdown>
  );
}
