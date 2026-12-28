/** A change as the service words it: the lines added and removed stand out from the rest. */
export function Diff({ text }: { text: string }) {
  return (
    <div className="diff">
      {text.split('\n').map((line, at) => (
        <div key={at} className={line.startsWith('+ ') ? 'add' : line.startsWith('- ') ? 'del' : undefined}>
          {line || ' '}
        </div>
      ))}
    </div>
  );
}
