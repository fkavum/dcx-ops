import { Group, Text, Textarea, type TextareaProps } from '@mantine/core'
import { ChooseFileButton } from './ChooseFileButton'
import { notKept } from './notKept'

interface SecretTextareaProps extends Omit<TextareaProps, 'value' | 'label' | 'onChange'> {
  label: string
  value: string
  onChange: (value: string) => void
}

/**
 * Several lines that are not shown, like a private key: pasted, or read from a chosen file. There is no text area of the type "password", so
 * the text is only drawn as dots; a browser that cannot do that shows it.
 */
export function SecretTextarea({ label, value, onChange, ...props }: SecretTextareaProps) {
  const lines = value.replace(/\r?\n$/, '').split('\n').length
  return (
    // All of the width in the form of a script.
    <div style={{ gridColumn: '1 / -1' }}>
      <Textarea
        {...props}
        label={label}
        value={value}
        autosize
        minRows={3}
        maxRows={8}
        classNames={{ input: 'secret-input' }}
        styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)' } }}
        {...notKept}
        onChange={(event) => onChange(event.currentTarget.value)}
      />
      <Group gap="xs" mt={4}>
        <ChooseFileButton label={label} onText={onChange} />
        {value && (
          <Text c="dimmed" fz="xs">
            {lines === 1 ? '1 line' : `${lines} lines`}
          </Text>
        )}
      </Group>
    </div>
  )
}
