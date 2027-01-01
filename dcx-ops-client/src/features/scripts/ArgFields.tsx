import type { ScriptArgConfig } from '../../api/types'
import { ArgField } from './ArgField'
import type { ArgValues } from './api'
import { hasField } from './formats'

interface ArgFieldsProps {
  args: ScriptArgConfig[]
  values: ArgValues
  onChange: (name: string, value: string) => void
}

export function ArgFields({ args, values, onChange }: ArgFieldsProps) {
  const entries = args.map((arg, index) => ({ arg, index }))
  // Not by name: while a script is written, two may have the same.
  const show = ({ arg, index }: (typeof entries)[number]) => (
    <ArgField key={index} arg={arg} value={values[arg.name] ?? ''} onChange={(value) => onChange(arg.name, value)} />
  )
  const fields = entries.filter(({ arg }) => arg.type !== 'flag' && hasField(arg.type))
  const flags = entries.filter(({ arg }) => arg.type === 'flag')
  return (
    <>
      {fields.length > 0 && <div className="scripts-fields">{fields.map(show)}</div>}
      {flags.length > 0 && <div className="scripts-flags">{flags.map(show)}</div>}
    </>
  )
}
