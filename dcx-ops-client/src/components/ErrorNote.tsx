import { Alert } from '@mantine/core'

/** Shows a failed query or mutation; renders nothing without an error. */
export function ErrorNote({ error }: { error: Error | null | undefined }) {
  return error ? (
    <Alert color="red" py="xs" role="alert" style={{ overflowWrap: 'anywhere' }}>
      {error.message}
    </Alert>
  ) : null
}
