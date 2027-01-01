import { Checkbox, MultiSelect, Select, Text, Textarea, TextInput, type SelectProps } from '@mantine/core'
import { useConfig } from '../../api/hooks'
import type { ScriptArgConfig } from '../../api/types'
import { SecretInput } from '../../components/SecretInput'
import { SecretTextarea } from '../../components/SecretTextarea'
import { nameWithLabel } from '../ssh/names'

interface ArgFieldProps {
  arg: ScriptArgConfig
  value: string
  onChange: (value: string) => void
}

/** The input for one argument of a script. */
export function ArgField({ arg, value, onChange }: ArgFieldProps) {
  // The backend says what is missing; the browser's own bubble would hide that.
  const common = { label: arg.label || arg.name, description: arg.help, withAsterisk: arg.required }
  if (arg.type === 'flag') {
    return <Checkbox label={common.label} description={common.description} checked={value === 'true'} onChange={(event) => onChange(String(event.currentTarget.checked))} />
  }

  if (arg.type === 'choice') {
    // Mantine cannot show a value twice, which a script being written may have for a moment.
    const data = [...new Set(arg.choices)].filter(Boolean).map((choice) => ({ value: choice, label: arg.choiceLabels[choice] ?? choice }))
    return arg.multiple ? (
      <MultiSelect {...common} data={data} value={value.split('\n').filter((item) => arg.choices.includes(item))} clearable placeholder={value ? undefined : 'none'} onChange={(items) => onChange(items.join('\n'))} />
    ) : (
      <Select {...common} data={data} value={value || null} clearable={!arg.required} placeholder="not set" onChange={(item) => onChange(item ?? '')} />
    )
  }

  if (arg.type === 'host') {
    return <HostSelect {...common} kinds={arg.kinds} value={value || null} clearable={!arg.required} placeholder="not set" onChange={(item) => onChange(item ?? '')} />
  }

  if (arg.type === 'secret' && arg.multiline) {
    return <SecretTextarea {...common} value={value} placeholder={arg.required ? undefined : 'not set'} onChange={onChange} />
  }

  if (arg.type === 'secret') {
    return <SecretInput {...common} value={value} placeholder={arg.required ? undefined : 'not set'} onChange={(event) => onChange(event.currentTarget.value)} />
  }

  const input = { ...common, value, spellCheck: false, autoComplete: 'off' }
  return arg.multiple ? (
    <Textarea {...input} autosize minRows={1} maxRows={8} placeholder="one on each line" onChange={(event) => onChange(event.currentTarget.value)} />
  ) : (
    <TextInput {...input} inputMode={arg.type === 'number' ? 'decimal' : undefined} onChange={(event) => onChange(event.currentTarget.value)} />
  )
}

/** The hosts of the config where something can run; the backend checks the same (ScriptArgConfig.HostsOf). */
function HostSelect({ kinds, ...select }: SelectProps & Pick<ScriptArgConfig, 'kinds'>) {
  const hosts = (useConfig().data?.config.hosts ?? []).filter(({ kind }) => kind !== 'git' && (kinds.length === 0 || kinds.includes(kind)))
  return (
    <Select
      {...select}
      data={hosts.map((host) => ({ value: host.name, label: nameWithLabel(host) }))}
      renderOption={({ option }) => (
        <div>
          <Text fz="xs">{option.label}</Text>
          <Text fz="xs" c="dimmed">
            {hosts.find(({ name }) => name === option.value)?.description}
          </Text>
        </div>
      )}
      nothingFoundMessage="No such host in General / Hosts / SSH"
    />
  )
}
