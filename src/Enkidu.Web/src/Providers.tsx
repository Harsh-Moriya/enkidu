import { useEffect, useState } from 'react';
import { models, providers, said, type Provider } from './api';
import { Icon } from './Icon';
import { matching, modelName, price, room, type Models } from './models';
import { PageBar } from './PageBar';
import { keyWords } from './providerFields';

// How many are listed before the words have to narrow them.
const most = 50;

/** The providers of models and where their keys stand, and the models that can be used now. */
export function Providers({ wide }: { wide: boolean }) {
  const [known, setKnown] = useState<Provider[] | null>(null);
  const [list, setList] = useState<Models | null>(null);
  const [words, setWords] = useState('');
  const [problem, setProblem] = useState('');
  useEffect(() => {
    void providers().then(setKnown, failure => setProblem(said(failure)));
    void models().then(setList, failure => setProblem(said(failure)));
  }, []);
  const found = list ? matching(list.items, words) : [];

  return (
    <>
      <PageBar title="Models and providers" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <p className="problem" role="alert">
            {problem}
          </p>
          {known && (
            <>
              <h2 className="group">Providers</h2>
              <div className="list">
                {known.map(one => (
                  <a key={one.name} className="row" href={`#/provider/${one.name}`}>
                    <span className={one.keySource || !one.keyName ? 'dot ok' : 'dot'} />
                    <span>
                      <span className="t">{one.name}</span>
                      <span className="small">{keyWords(one)}</span>
                    </span>
                    <Icon name="next" />
                  </a>
                ))}
              </div>
            </>
          )}
          {list && (
            <>
              <h2 className="group">Models</h2>
              <input className="input" type="search" aria-label="Search models" placeholder="Search models" value={words} onChange={event => setWords(event.target.value)} />
              <ul className="list" aria-label="Models">
                {found.slice(0, most).map(one => (
                  <li key={one.id} className="row">
                    <span>
                      <span className="t">{modelName(one.id)}</span>
                      <span className="small">
                        {[one.provider, one.contextLength && room(one.contextLength), price(one) && `${price(one)} per million`, one.acceptsImages && 'images']
                          .filter(Boolean)
                          .join(' · ')}
                      </span>
                    </span>
                    {one.id === list.defaultModel && <span className="tag">default</span>}
                  </li>
                ))}
              </ul>
              {found.length > most && <p className="note">{found.length - most} more. Add words to narrow the list.</p>}
              {found.length === 0 && (
                <p className="note">{words.trim() ? 'No model matches.' : "No model can be used. A provider's key may be missing."}</p>
              )}
            </>
          )}
        </div>
      </div>
    </>
  );
}
