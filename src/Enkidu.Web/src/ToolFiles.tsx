import type { ToolFile } from './api';

/** The files of a tool's folder, each with its text to read. */
export function ToolFiles({ files, open }: { files: ToolFile[]; open?: boolean }) {
  return files.map(file => (
    <details key={file.path} className="card file-text" open={open}>
      <summary>{file.path}</summary>
      {file.text === null ? <p className="note">{file.bytes} bytes that cannot be shown as text.</p> : <pre>{file.text}</pre>}
    </details>
  ));
}
