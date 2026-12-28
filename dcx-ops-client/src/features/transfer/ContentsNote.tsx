import { Text } from '@mantine/core'
import type { ExportSummary } from './api'
import { describe } from './describe'

/** What an export holds and what it does not. */
export function ContentsNote({ summary }: { summary: ExportSummary }) {
  const { inside, outside } = describe(summary)
  return (
    <div>
      <Text fz="sm">
        <b>In the file:</b> {inside}
      </Text>
      {outside && (
        <Text fz="sm">
          <b>Not in it:</b> {outside}
        </Text>
      )}
    </div>
  )
}
