/** What is typed into a search field, with its switches. */
export interface SearchQuery {
  text: string
  regex: boolean
  matchCase: boolean
  wholeWord: boolean
}

export const noQuery: SearchQuery = { text: '', regex: false, matchCase: false, wholeWord: false }

/** Calls back with the place of everything that is found in a line, at most this many times. */
export type Matcher = (line: string, found: (start: number, length: number) => void) => void

/** One line full of dots and a search for "." must not fill the memory. */
const MAX_PER_LINE = 100

const escape = (text: string) => text.replace(/[\\^$.*+?()[\]{}|/-]/g, '\\$&')

/** Undefined for an empty search. An expression that is wrong, or could hang the page, is an error in words. */
export function compile({ text, regex, matchCase, wholeWord }: SearchQuery): { match: Matcher; error?: undefined } | { match?: undefined; error?: string } {
  if (!text) return {}
  const source = regex ? text : escape(text)
  let expression: RegExp
  try {
    expression = new RegExp(wholeWord ? `(?<!\\w)(?:${source})(?!\\w)` : source, matchCase ? 'g' : 'gi')
  } catch (e) {
    return { error: (e as Error).message.replace(/^Invalid regular expression: (\/.*\/\w*: )?/, '') }
  }
  if (regex && isSlow(expression, text)) return { error: 'This expression would take too long. Avoid a repetition inside a repetition, like (a+)+' }

  return {
    match(line, found) {
      expression.lastIndex = 0
      for (let i = 0; i < MAX_PER_LINE; i++) {
        const match = expression.exec(line)
        if (!match) return
        if (match[0].length > 0) found(match.index, match[0].length)
        else expression.lastIndex++ // "a*" is found everywhere, as nothing
      }
    },
  }
}

/**
 * The browser has no time limit for expressions. The slow ones show themselves on lines that nearly match: the time explodes with their length,
 * so it is measured on longer and longer ones, and stops long before it hurts.
 */
function isSlow(expression: RegExp, text: string) {
  const signs = new Set([...text.replace(/\\./g, '').replace(/[^\p{L}\p{N}]/gu, '').slice(0, 30), ...'a1 .-/'])
  for (const sign of signs) {
    for (const length of [12, 16, 20, 24, 60, 200, 600, 2000]) {
      const start = performance.now()
      expression.lastIndex = 0
      expression.test(sign.repeat(length) + '\u0001')
      if (performance.now() - start > 25) return true
    }
  }
  return false
}
