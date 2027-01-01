import { useEffect, useState } from 'react';
import {
  changeModelSettings,
  imageModels,
  models,
  modelSettings,
  said,
  serviceSettings,
  setChatFolder,
  setDailyCap,
  setTimeZone,
  speechModels,
  status,
  type ModelChange,
  type ModelSettings,
  type ServiceSettings,
  type Status,
} from './api';
import { Field } from './Field';
import type { Model } from './models';
import { modelOptions, zoneOptions } from './options';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { Select } from './Select';
import { Switch } from './Switch';
import { TypedSetting } from './TypedSetting';

const zones = Intl.supportedValuesOf('timeZone');

/** The models used where none is named, and the limits and places of the service. */
export function Settings({ wide }: { wide: boolean }) {
  const [settings, setSettings] = useState<ModelSettings | null>(null);
  const [limits, setLimits] = useState<ServiceSettings | null>(null);
  const [service, setService] = useState<Status | null>(null);
  const [known, setKnown] = useState<Model[]>([]);
  const [drawers, setDrawers] = useState<{ id: string; name: string }[]>([]);
  const [writers, setWriters] = useState<{ id: string; name: string }[]>([]);
  const [done, setDone] = useState('');
  const [problem, setProblem] = useState('');

  useEffect(() => {
    const failed = (failure: unknown) => setProblem(said(failure));
    void modelSettings().then(setSettings, failed);
    void serviceSettings().then(setLimits, failed);
    void status().then(setService, failed);
    // Without the list the settings are still shown, with why nothing else can be chosen.
    void models().then(read => setKnown(read.items), failed);
    void imageModels().then(read => setDrawers(read.items), failed);
    void speechModels().then(read => setWriters(read.items), failed);
  }, []);

  // Says how a change went, and gives what it answered with when it was made.
  async function attempt<T>(change: () => Promise<T>): Promise<T | undefined> {
    setDone('');
    setProblem('');
    try {
      const made = await change();
      setDone('Saved.');
      return made;
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }
  }

  async function change(asked: ModelChange) {
    const made = await attempt(() => changeModelSettings(asked));
    if (made) {
      setSettings(made);
    }
  }

  async function changeLimits(asked: () => Promise<ServiceSettings>) {
    const made = await attempt(asked);
    if (made) {
      setLimits(made);
    }

    return made;
  }

  const chooseZone = (chosen: string | null) =>
    attempt(async () => {
      await setTimeZone(chosen);
      setService(await status());
    });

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

  const zone = service?.timeZone?.set ? service.timeZone.id : '';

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
              {drawers.length > 0 && (
                <Field label="Image model" id="imageModel" hint="Makes a picture when a message chooses none.">
                  <Select
                    id="imageModel"
                    label="Image model"
                    search="Search image models"
                    value={settings.imageModel}
                    options={drawers.map(one => ({ value: one.id, title: one.name }))}
                    onChange={imageModel => void change({ imageModel })}
                  />
                </Field>
              )}
              {writers.length > 0 && (
                <>
                  <Field label="Speech to text" id="speechModel" hint="Writes out what you say into the microphone.">
                    <Select
                      id="speechModel"
                      label="Speech to text"
                      search="Search speech models"
                      value={settings.speechModel}
                      options={writers.map(one => ({ value: one.id, title: one.name }))}
                      onChange={speechModel => void change({ speechModel })}
                    />
                  </Field>
                  <div className="list">
                    <Switch
                      label="Clean up what I say"
                      hint="with the model for small jobs"
                      on={settings.tidiesSpeech}
                      onChange={tidiesSpeech => void change({ tidiesSpeech })}
                    />
                  </div>
                </>
              )}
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
          {limits && service && (
            <>
              <h2 className="group">Limits and places</h2>
              <TypedSetting
                id="dailyCap"
                label="Most that tasks may spend in a day, in dollars"
                hint="Changing it asks you to confirm it is you. Empty for no limit."
                type="number"
                min={0}
                step="any"
                placeholder="no limit"
                kept={limits.dailyCapUsd?.toString() ?? ''}
                save={async typed => {
                  const made = await changeLimits(() => confirmed(() => setDailyCap(typed ? Number(typed) : null)));
                  return made && (made.dailyCapUsd?.toString() ?? '');
                }}
              />
              <TypedSetting
                id="chatFolder"
                label="Folder a chat works in"
                hint={`Where a chat outside a space works, on the server. Empty for ${limits.standardChatFolder}`}
                autoCapitalize="off"
                placeholder="the chat folder"
                kept={limits.chatFolder ?? ''}
                save={async typed => {
                  const made = await changeLimits(() => setChatFolder(typed || null));
                  return made && (made.chatFolder ?? '');
                }}
              />
              <Field label="Time zone" id="zone" hint="Times are read and shown in it.">
                <Select
                  id="zone"
                  label="Time zone"
                  search="Search time zones"
                  value={zone}
                  options={[
                    { value: '', title: "The server's own", small: zone ? '' : service.timeZone?.id },
                    ...zoneOptions(zones, zone),
                  ]}
                  onChange={chosen => void chooseZone(chosen || null)}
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
