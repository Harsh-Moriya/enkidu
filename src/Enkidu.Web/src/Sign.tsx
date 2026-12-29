// The sign DINGIR, U+1202D, drawn here so that it looks the same on every device: one wedge, turned four ways.
const wedge = 'M-24 -92Q0 -86 24 -92C15 -52 8 -18 3.4 14L3 102L-3 102L-3.4 14C-8 -18 -15 -52 -24 -92Z';

export function Sign({ className }: { className?: string }) {
  return (
    <svg className={className} viewBox="-4 -4 200 200" aria-hidden="true">
      <g transform="translate(92 92)">
        {[0, -45, -90, -135].map(turn => (
          <path key={turn} d={wedge} transform={`rotate(${turn})`} />
        ))}
      </g>
    </svg>
  );
}
