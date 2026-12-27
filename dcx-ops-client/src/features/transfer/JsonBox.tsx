import { Box, type BoxProps } from '@mantine/core'
import type { ComponentPropsWithRef } from 'react'

/**
 * A plain text area of a fixed height for a whole export. Not Mantine's: that one can measure its content, and long lines that wrap,
 * spell checking and a React value would all make a paste of some MB slow.
 */
export function JsonBox(props: BoxProps & ComponentPropsWithRef<'textarea'>) {
  return <Box component="textarea" className="json-box" rows={10} wrap="off" spellCheck={false} autoComplete="off" autoCapitalize="off" {...props} />
}
