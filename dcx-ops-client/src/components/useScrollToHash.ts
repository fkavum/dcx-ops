import { useEffect, useRef } from 'react'
import { useLocation } from 'react-router-dom'

/** For a panel that other pages link to with #name. "ready": what is above it is there, and pushes it down no more. */
export function useScrollToHash(name: string, ready: boolean) {
  const panel = useRef<HTMLDivElement>(null)
  const { hash } = useLocation()
  useEffect(() => {
    if (hash === `#${name}` && ready) panel.current?.scrollIntoView()
  }, [hash, name, ready])
  return panel
}
