import { EmptyState } from '../components/EmptyState'
import { Page } from '../components/Page'

export function Placeholder({ title, summary }: { title: string; summary?: string }) {
  return (
    <Page title={title}>
      <EmptyState title="Not available yet">{summary}</EmptyState>
    </Page>
  )
}
