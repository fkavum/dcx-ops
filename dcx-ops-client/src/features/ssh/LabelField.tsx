import { TextInput } from '@mantine/core'

interface LabelFieldProps {
  value: string
  onChange: (value: string) => void
}

/** What a machine is, in a word of the user's own. */
export function LabelField({ value, onChange }: LabelFieldProps) {
  return (
    <TextInput
      label="Label"
      description="A word of your own for what this machine is, for example prod. It is shown beside the name wherever a machine is chosen, and a script can get it. Letters, digits, dot, dash and underscore; empty: none"
      placeholder="prod"
      maxLength={32}
      value={value}
      onChange={(event) => onChange(event.currentTarget.value)}
      autoComplete="off"
      spellCheck={false}
    />
  )
}
