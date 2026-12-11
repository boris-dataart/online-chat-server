import { useState, type FormEvent, type ReactNode } from 'react';
import { ApiError, describeError } from '../../api/errors';
import { RoomErrors, type RoomSettings } from '../../api/rooms';
import { Limits } from '../../limits';
import { Notice } from '../../ui/Notice';
import { TextArea } from '../../ui/TextArea';
import { TextField } from '../../ui/TextField';
import layout from '../../ui/layout.module.css';

interface RoomSettingsFormProps {
  id: string;
  initial: RoomSettings;
  /** Resolves when saved. Rejections are shown on the form: a taken name goes to the name field (INV-60). */
  onSubmit: (settings: RoomSettings) => Promise<void>;
  onBusyChange?: (busy: boolean) => void;
  /** Buttons rendered inside the form (the modal passes none and uses its footer with `form={id}`). */
  children?: ReactNode;
}

/** Name, description and visibility: the Create Room dialog and the Settings tab (Appendix A). */
export function RoomSettingsForm({ id, initial, onSubmit, onBusyChange, children }: RoomSettingsFormProps) {
  const [name, setName] = useState(initial.name);
  const [description, setDescription] = useState(initial.description);
  const [visibility, setVisibility] = useState(initial.visibility);
  const [nameError, setNameError] = useState<string>();
  const [descriptionError, setDescriptionError] = useState<string>();
  const [formError, setFormError] = useState<string>();

  async function submit(event: FormEvent) {
    event.preventDefault();
    setFormError(undefined);
    const trimmed = name.trim();
    const nextNameError = trimmed.length === 0 ? 'Enter a room name.' : undefined;
    const nextDescriptionError =
      description.length > Limits.MaxRoomDescriptionLength
        ? `At most ${Limits.MaxRoomDescriptionLength} characters.`
        : undefined;
    setNameError(nextNameError);
    setDescriptionError(nextDescriptionError);
    if (nextNameError || nextDescriptionError) return;

    onBusyChange?.(true);
    try {
      await onSubmit({ name: trimmed, description: description.trim(), visibility });
    } catch (error) {
      if (error instanceof ApiError && error.code === RoomErrors.nameTaken) {
        setNameError('A room with this name already exists.');
      } else if (error instanceof ApiError && error.fieldErrors.name) {
        setNameError(error.fieldErrors.name);
      } else if (error instanceof ApiError && error.fieldErrors.description) {
        setDescriptionError(error.fieldErrors.description);
      } else {
        setFormError(describeError(error));
      }
    } finally {
      onBusyChange?.(false);
    }
  }

  return (
    <form id={id} className={layout.form} onSubmit={(e) => void submit(e)} noValidate>
      {formError ? <Notice tone="error">{formError}</Notice> : null}
      <TextField
        label="Room name"
        value={name}
        maxLength={Limits.MaxRoomNameLength}
        onChange={(e) => setName(e.target.value)}
        error={nameError}
        autoComplete="off"
        data-autofocus
      />
      <TextArea
        label="Description"
        value={description}
        onChange={(e) => setDescription(e.target.value)}
        error={descriptionError}
        hint={`Optional, up to ${Limits.MaxRoomDescriptionLength} characters.`}
      />
      <fieldset className={layout.radioGroup}>
        <legend>Visibility</legend>
        <label className={layout.radio}>
          <input type="radio" name={`${id}-visibility`} checked={visibility === 'public'} onChange={() => setVisibility('public')} />
          Public: listed in the catalog, anyone can join
        </label>
        <label className={layout.radio}>
          <input type="radio" name={`${id}-visibility`} checked={visibility === 'private'} onChange={() => setVisibility('private')} />
          Private: not listed, joining is by invitation only
        </label>
      </fieldset>
      {children}
    </form>
  );
}
