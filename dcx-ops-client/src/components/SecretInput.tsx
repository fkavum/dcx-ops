import { TextInput, type TextInputProps } from '@mantine/core'

// A field of the type "password" makes the browser offer to save what is in it. Firefox keeps the text of other fields to restore a tab, so there it
// is the better choice; everywhere else the text is only drawn as dots.
const drawsDots = CSS.supports('-webkit-text-security', 'disc') && !CSS.supports('-moz-appearance', 'none')

/** One line that is not shown, and that no browser or password manager should keep. */
export function SecretInput(props: TextInputProps) {
  return (
    <TextInput
      {...props}
      type={drawsDots ? 'text' : 'password'}
      classNames={{ input: 'secret-input' }}
      autoComplete="off"
      autoCapitalize="off"
      autoCorrect="off"
      spellCheck={false}
      data-1p-ignore
      data-lpignore="true"
      data-bwignore
    />
  )
}
