import { Stack } from '@mantine/core'
import type { ScriptArgConfig } from '../../api/types'
import { ArgField } from '../scripts/ArgField'

interface ArgFieldsProps {
  args: ScriptArgConfig[]
  values: Record<string, string>
  onChange: (values: Record<string, string>) => void
}

export function ArgFields({ args, values, onChange }: ArgFieldsProps) {
  return (
    <Stack gap="xs">
      {args.map((arg) => (
        <ArgField key={arg.name} arg={arg} value={values[arg.name] ?? arg.default ?? ''} onChange={(value) => onChange({ ...values, [arg.name]: value })} />
      ))}
    </Stack>
  )
}
