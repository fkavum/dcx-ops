import { ActionIcon, Button, Group, Input, Stack, TextInput } from '@mantine/core'
import { useState } from 'react'

/** What the backend sends in place of a stored value. Sent back, it leaves the value as it is. */
const MASK = '********'

interface VariablesFieldProps {
  label: string
  description?: string
  value: Record<string, string>
  onChange: (value: Record<string, string>) => void
  error?: string
}

/** Environment variables: names and values. Stored values are not shown; typing replaces them. */
export function VariablesField({ label, description, value, onChange, error }: VariablesFieldProps) {
  // Rows, because a name that is being typed may be empty or there twice for a moment.
  const [rows, setRows] = useState(() => Object.entries(value).map(([name, text]) => ({ name, text })))
  const update = (next: typeof rows) => {
    setRows(next)
    onChange(Object.fromEntries(next.filter(({ name }) => name.trim()).map(({ name, text }) => [name.trim(), text])))
  }
  const change = (index: number, part: Partial<(typeof rows)[number]>) => update(rows.map((row, i) => (i === index ? { ...row, ...part } : row)))

  return (
    <Input.Wrapper label={label} description={description} error={error} size="xs">
      <Stack gap={4} mt={4}>
        {rows.map((row, index) => {
          const isStored = row.text === MASK
          return (
            <Group key={index} gap={4} wrap="nowrap">
              <TextInput w={200} aria-label="Name" placeholder="NAME" value={row.name} disabled={isStored} title={isStored ? 'Remove it and add it again to use another name' : undefined} onChange={(event) => change(index, { name: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
              <TextInput flex={1} aria-label={`Value of ${row.name}`} placeholder={isStored ? 'stored; type to replace it' : 'value'} value={isStored ? '' : row.text} onChange={(event) => change(index, { text: event.currentTarget.value })} autoComplete="off" spellCheck={false} />
              <ActionIcon aria-label={`Remove ${row.name || 'this line'}`} onClick={() => update(rows.filter((_, i) => i !== index))}>
                ✕
              </ActionIcon>
            </Group>
          )
        })}
        <Group>
          <Button size="compact-xs" variant="default" onClick={() => setRows([...rows, { name: '', text: '' }])}>
            Add a variable
          </Button>
        </Group>
      </Stack>
    </Input.Wrapper>
  )
}
