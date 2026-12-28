import { Button, CopyButton, Tooltip } from '@mantine/core'

/** The command that opens a session in the user's own terminal. */
export function CopyAttachCommand({ command }: { command: string }) {
  return (
    <CopyButton value={command}>
      {({ copied, copy }) => (
        <Tooltip label={command}>
          <Button size="compact-xs" variant="default" style={{ flexShrink: 0 }} onClick={copy}>
            {copied ? 'Copied' : 'Copy command to attach'}
          </Button>
        </Tooltip>
      )}
    </CopyButton>
  )
}
