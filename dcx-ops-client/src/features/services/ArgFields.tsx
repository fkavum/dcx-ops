import { Checkbox, Select, Stack, TextInput } from '@mantine/core'
import type { ScriptArgConfig } from '../../api/types'

interface ArgFieldsProps {
  args: ScriptArgConfig[]
  values: Record<string, string>
  onChange: (values: Record<string, string>) => void
}

export function ArgFields({ args, values, onChange }: ArgFieldsProps) {
  return (
    <Stack gap="xs">
      {args.map((arg) => {
        const value = values[arg.name] ?? arg.default ?? ''
        const set = (next: string) => onChange({ ...values, [arg.name]: next })
        const common = { label: arg.label ?? arg.name, description: arg.help }
        switch (arg.type) {
          case 'flag':
            return (
              <Checkbox
                key={arg.name}
                {...common}
                checked={value === 'true'}
                onChange={(event) => set(String(event.currentTarget.checked))}
              />
            )
          case 'choice':
            return (
              <Select key={arg.name} {...common} data={arg.choices} clearable value={value || null} onChange={(next) => set(next ?? '')} />
            )
          default:
            return <TextInput key={arg.name} {...common} value={value} onChange={(event) => set(event.currentTarget.value)} />
        }
      })}
    </Stack>
  )
}
