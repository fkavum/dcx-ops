import { Textarea } from '@mantine/core'
import { useState } from 'react'

interface LinesFieldProps {
  label: string
  description?: string
  placeholder?: string
  value: string[]
  onChange: (lines: string[]) => void
  error?: string
}

/** A list of texts, one on each line. No quoting: a line is taken as it is. */
export function LinesField({ value, onChange, ...input }: LinesFieldProps) {
  // Keeps the empty line that is being typed.
  const [text, setText] = useState(value.join('\n'))
  const toLines = (typed: string) => typed.split('\n').filter((line) => line.trim())
  const shown = JSON.stringify(toLines(text)) === JSON.stringify(value) ? text : value.join('\n')
  return (
    <Textarea
      {...input}
      autosize
      minRows={1}
      maxRows={12}
      styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
      value={shown}
      onChange={(event) => {
        setText(event.currentTarget.value)
        onChange(toLines(event.currentTarget.value))
      }}
      autoComplete="off"
      spellCheck={false}
    />
  )
}
