import { Icon } from './Icon';
import { modelName } from './models';

/** The model a chat is answered by, in its message box. */
export function ModelChoice({ model, reasoning, onClick }: { model: string | null; reasoning: string | null; onClick: () => void }) {
  const label = [model ? modelName(model) : 'Default model', reasoning].filter(Boolean).join(' · ');
  return (
    <button type="button" className="model" aria-label={`Model: ${label}`} onClick={onClick}>
      <span>{label}</span>
      <Icon name="down" />
    </button>
  );
}
