export const isProduction = (name: string) => /^prod/i.test(name)

const usual = ['local', 'dev', 'prod']

/** Without repeats, whatever the case: local, dev and prod first, then the others as they come. */
export function sortEnvironments(names: string[]) {
  const found = new Map(names.map((name) => [name.toLowerCase(), name] as const))
  return [...usual.filter((name) => found.has(name)), ...[...found.keys()].filter((name) => !usual.includes(name))].map((name) => found.get(name)!)
}
