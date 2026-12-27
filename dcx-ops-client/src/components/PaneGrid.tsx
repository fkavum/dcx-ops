import { Children, type ReactNode } from 'react'

/** Terminal panes side by side: fills the height that is left in <Page fill>, and scrolls when they would get too small. */
export function PaneGrid({ children }: { children: ReactNode }) {
  const count = Children.toArray(children).length
  const columns = count <= 1 ? 1 : count <= 4 ? 2 : 3
  return (
    <div
      style={{
        flex: '1 1 0',
        minHeight: 260,
        overflow: 'auto',
        display: 'grid',
        gap: 8,
        // At most `columns`, fewer when a pane would be narrower than 480px.
        gridTemplateColumns: `repeat(auto-fit, minmax(min(100%, max(480px, 100% / ${columns} - 8px)), 1fr))`,
        gridAutoRows: 'minmax(240px, 1fr)',
      }}
    >
      {children}
    </div>
  )
}
