import type { ScriptConfig } from '../../api/types'
import { groupOf } from './api'

/** "build", "build-2", "build-3": the first one that is not taken. */
export function freeId(id: string, taken: string[], separator = '-') {
  let free = id
  for (let i = 2; taken.includes(free); i++) free = `${id}${separator}${i}`
  return free
}

export interface Category {
  name: string
  scripts: ScriptConfig[]
}

/** The list as it is shown: categories in the order of their first script. */
export const categoriesOf = (scripts: ScriptConfig[]): Category[] =>
  [...new Set(scripts.map(groupOf))].map((name) => ({ name, scripts: scripts.filter((script) => groupOf(script) === name) }))

/** What to send for a new arrangement: every id, and the category of each script that has another one now. */
export function toOrder(categories: Category[]) {
  const all = categories.flatMap(({ name, scripts }) => scripts.map((script) => ({ script, name })))
  return {
    order: all.map(({ script }) => script.id),
    groups: Object.fromEntries(all.filter(({ script, name }) => groupOf(script) !== name).map(({ script, name }) => [script.id, name])),
  }
}

/** A script to a place in a category. */
export function moveScript(categories: Category[], id: string, to: string, index: number): Category[] {
  const script = categories.flatMap(({ scripts }) => scripts).find((item) => item.id === id)!
  return categories.map(({ name, scripts }) => {
    const rest = scripts.filter((item) => item.id !== id)
    return { name, scripts: name === to ? rest.toSpliced(index, 0, script) : rest }
  })
}
