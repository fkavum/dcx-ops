import { Checkbox, Select, TextInput } from '@mantine/core'
import type { ScriptArgConfig } from '../../api/types'
import type { ArgValues } from './api'

interface ArgFieldsProps {
  args: ScriptArgConfig[]
  values: ArgValues
  onChange: (name: string, value: string) => void
}

export function ArgFields({ args, values, onChange }: ArgFieldsProps) {
  const fields = args.filter(({ type }) => type !== 'flag' && type !== 'fixed')
  const flags = args.filter(({ type }) => type === 'flag')
  return (
    <>
      {fields.length > 0 && (
        <div className="scripts-fields">
          {fields.map((arg) => {
            const common = { label: arg.label ?? arg.name, description: arg.help, required: arg.required }
            return arg.type === 'choice' ? (
              <Select
                key={arg.name}
                {...common}
                data={arg.choices}
                value={values[arg.name] || null}
                clearable={!arg.required}
                placeholder="not set"
                onChange={(value) => onChange(arg.name, value ?? '')}
              />
            ) : (
              <TextInput
                key={arg.name}
                {...common}
                // The backend says what is missing; the browser's own bubble would hide that.
                required={false}
                withAsterisk={arg.required}
                value={values[arg.name]}
                spellCheck={false}
                autoComplete="off"
                onChange={(event) => onChange(arg.name, event.currentTarget.value)}
              />
            )
          })}
        </div>
      )}
      {flags.length > 0 && (
        <div className="scripts-flags">
          {flags.map((arg) => (
            <Checkbox
              key={arg.name}
              label={arg.label ?? arg.name}
              description={arg.help}
              checked={values[arg.name] === 'true'}
              onChange={(event) => onChange(arg.name, String(event.currentTarget.checked))}
            />
          ))}
        </div>
      )}
    </>
  )
}
