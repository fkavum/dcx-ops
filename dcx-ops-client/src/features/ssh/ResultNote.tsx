import { Alert, Code, Text } from '@mantine/core'
import { explanations } from '../status/problems'
import type { SshResult } from './api'

/** Outcome of an install or a test: what it means, then what the program said. */
export function ResultNote({ result }: { result: SshResult }) {
  const explanation = result.problem && explanations[result.problem]
  return (
    <Alert color={result.ok ? 'teal' : 'red'} py="xs" role="status">
      <Text fz="sm" fw={600}>
        {result.ok ? `OK, ${result.milliseconds} ms` : (result.hint ?? `Failed${result.exitCode >= 0 ? ` with exit code ${result.exitCode}` : ''}`)}
      </Text>
      {explanation && (
        <details>
          <summary>What does this mean?</summary>
          <Text fz="xs">{explanation}</Text>
        </details>
      )}
      {result.output && (
        <Code block mt={4} title={result.command} style={{ whiteSpace: 'pre-wrap' }}>
          {result.output}
        </Code>
      )}
    </Alert>
  )
}
