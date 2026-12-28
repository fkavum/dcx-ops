// The date in the path of a log file, as Core/Config/LogPath.cs reads it.

const token = /%DATE(?::([^%]*))?%/g

const parts = (now: Date): Record<string, string> => {
  const pad = (value: number) => String(value).padStart(2, '0')
  return { yyyy: String(now.getFullYear()), yy: String(now.getFullYear()).slice(-2), MM: pad(now.getMonth() + 1), dd: pad(now.getDate()) }
}

export const hasDate = (path: string) => path.search(token) >= 0

/** Today's name of the file. */
export const fillDate = (path: string, now = new Date()) => path.replace(token, (_, format?: string) => (format ?? 'yyyyMMdd').replace(/yyyy|yy|MM|dd/g, (part) => parts(now)[part]))

export const dateFormats = ['yyyyMMdd', 'yyyy-MM-dd', 'yyyy_MM_dd', 'yyyy.MM.dd', 'dd-MM-yyyy', 'yyMMdd']
export const toToken = (format: string) => (format === 'yyyyMMdd' ? '%DATE%' : `%DATE:${format}%`)

/** "logs/web-2026-05-30.log" is one day's file; this is the path for every day. Undefined when there is no date in it. */
export function generalize(path: string): string | undefined {
  if (hasDate(path)) return undefined
  const found = [
    { format: 'yyyy-MM-dd', pattern: /(?<!\d)20\d\d-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01])(?!\d)/ },
    { format: 'yyyy_MM_dd', pattern: /(?<!\d)20\d\d_(?:0[1-9]|1[0-2])_(?:0[1-9]|[12]\d|3[01])(?!\d)/ },
    { format: 'yyyy.MM.dd', pattern: /(?<!\d)20\d\d\.(?:0[1-9]|1[0-2])\.(?:0[1-9]|[12]\d|3[01])(?!\d)/ },
    { format: 'dd-MM-yyyy', pattern: /(?<!\d)(?:0[1-9]|[12]\d|3[01])-(?:0[1-9]|1[0-2])-20\d\d(?!\d)/ },
    { format: 'yyyyMMdd', pattern: /(?<!\d)20\d\d(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01])(?!\d)/ },
  ].find(({ pattern }) => pattern.test(path))
  return found && path.replace(found.pattern, toToken(found.format))
}
