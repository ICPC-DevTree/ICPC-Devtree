import '@testing-library/jest-dom/vitest'
import { cleanup } from '@testing-library/react'
import { afterEach } from 'vitest'
import { clearFetchCache } from '../useFetch'
import { resetProblemLibraryCache } from '../lib/problemLibraryCache'

// The page-data cache must not leak answers from one test into the next.
afterEach(() => { cleanup(); clearFetchCache(); resetProblemLibraryCache() })
