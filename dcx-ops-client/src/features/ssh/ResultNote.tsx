import { Alert, Code, Text } from '@mantine/core'
import type { SshResult } from './api'

/** Outcome of an install or a test. */
export function ResultNote({ result }: { result: SshResult }) {
  return (
    <Alert color={result.ok ? 'teal' : 'red'} py="xs" role="status">
      <Text fz="sm" fw={600}>
        {result.ok ? `OK, ${result.milliseconds} ms` : `Failed${result.exitCode >= 0 ? ` with exit code ${result.exitCode}` : ''}`}
      </Text>
      {result.hint && <Text fz="sm">{result.hint}</Text>}
      {result.output && (
        <Code block mt={4} title={result.command} style={{ whiteSpace: 'pre-wrap' }}>
          {result.output}
        </Code>
      )}
    </Alert>
  )
}
