import { useEffect, useState } from 'react';
import { changeModelSettings, models, modelSettings, said, type ModelChange, type ModelSettings } from './api';
import { Field } from './Field';
import type { Model } from './models';
import { modelOptions } from './options';
import { PageBar } from './PageBar';
import { Select } from './Select';

/** The models used where none is named, each changed as it is chosen. */
export function Settings({ wide }: { wide: boolean }) {
  const [settings, setSettings] = useState<ModelSettings | null>(null);
  const [known, setKnown] = useState<Model[]>([]);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  useEffect(() => {
    void modelSettings().then(setSettings, failure => setProblem(said(failure)));
    // Without the list the settings are still shown, with why nothing else can be chosen.
    void models().then(
      read => setKnown(read.items),
      failure => setProblem(said(failure)),
    );
  }, []);

  async function change(asked: ModelChange) {
    setDone('');
    setProblem('');
    try {
      setSettings(await changeModelSettings(asked));
      setDone('Saved.');
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  const model = (id: 'defaultModel' | 'cheapModel', label: string, value: string, hint: string) => (
    <Field label={label} id={id} hint={hint}>
      <Select
        id={id}
        label={label}
        search="Search models"
        value={value}
        options={modelOptions(known, value)}
        onChange={chosen => void change({ [id]: chosen })}
      />
    </Field>
  );

  return (
    <>
      <PageBar title="Settings" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          {settings && (
            <>
              <h2 className="group">Models</h2>
              {model('defaultModel', 'Default model', settings.defaultModel, 'Answers every chat that chose none.')}
              {model('cheapModel', 'Model for small jobs', settings.cheapModel, 'Titles, summaries and web searches.')}
              <Field label="Reasoning" id="reasoning" hint="A chat and an agent can say their own.">
                <Select
                  id="reasoning"
                  label="Reasoning"
                  value={settings.reasoning ?? ''}
                  options={[
                    { value: '', title: 'Automatic', small: 'off for the built-in model only' },
                    { value: 'default', title: 'As each model has it' },
                    { value: 'off', title: 'Off for every model' },
                  ]}
                  onChange={reasoning => void change({ reasoning })}
                />
              </Field>
            </>
          )}
          <p className="note said" role="status">
            {done}
          </p>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
