export interface Place {
  target: string
  database: string
}

/** Without a database: the target's own. */
export const browseUrl = (base: string, target: string, database?: string) =>
  `${base}/browse/${encodeURIComponent(target)}${database ? `?${new URLSearchParams({ database })}` : ''}`

export function compareUrl(base: string, left: Place, right: Place) {
  const query = new URLSearchParams({ left: left.target, leftDatabase: left.database, right: right.target, rightDatabase: right.database })
  return `${base}/compare?${query}`
}
