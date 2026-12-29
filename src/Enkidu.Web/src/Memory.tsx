import { useEffect, useState } from 'react';
import { memoryFiles, said, type MemoryFile } from './api';
import { Icon } from './Icon';
import { memoryQuery, namesOfMemory } from './memoryNames';
import { PageBar } from './PageBar';

/** The notes that go into prompts: those for every agent, each space's and each agent's. */
export function Memory({ wide }: { wide: boolean }) {
  const [files, setFiles] = useState<MemoryFile[] | null>(null);
  const [problem, setProblem] = useState('');

  useEffect(() => {
    void memoryFiles().then(
      read => setFiles(read.items),
      failure => setProblem(said(failure)),
    );
  }, []);

  const group = (name: string, targets: string[]) => {
    const within = files?.filter(file => targets.includes(file.target)) ?? [];
    return (
      within.length > 0 && (
        <>
          <h2 className="group">{name}</h2>
          <div className="list">
            {within.map(file => {
              const query = memoryQuery(file);
              return (
                <a key={query} className="row" href={`#/memory/edit?${query}`}>
                  <span>
                    <span className="t">{namesOfMemory(file).title}</span>
                    <span className="small">
                      {file.characters} characters{file.target === 'agent' && file.space ? ` · ${file.space}` : ''}
                    </span>
                  </span>
                  <Icon name="next" />
                </a>
              );
            })}
          </div>
        </>
      )
    );
  };

  return (
    <>
      <PageBar title="Memory" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {group('For every agent', ['user', 'instructions', 'learning'])}
          {group('Spaces', ['space'])}
          {group('Agents', ['agent'])}
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
