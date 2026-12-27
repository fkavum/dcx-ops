import { Code, List } from '@mantine/core'
import type { ReviewItem } from './api'

/** What may not fit another PC. */
export function ReviewList({ items }: { items: ReviewItem[] }) {
  return (
    <List fz="sm">
      {items.map((item) => (
        <List.Item key={`${item.where} ${item.value}`}>
          {item.where}
          {item.value && (
            <>
              : <Code>{item.value}</Code>
            </>
          )}
          , {item.note}
        </List.Item>
      ))}
    </List>
  )
}
