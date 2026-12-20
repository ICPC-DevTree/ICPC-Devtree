export type Module = { path: string; name: string; summary: string; part: number; access: 'public' | 'user' | 'coach' }

export const modules: Module[] = [
  { path: '/problems', name: 'Problem Library', summary: 'Browse ICPC, ECPC and Codeforces problems with editorials.', part: 3, access: 'public' },
  { path: '/progress', name: 'Progress Tracker', summary: 'Solved counts, weak topics, streaks and what to solve next.', part: 4, access: 'user' },
  { path: '/errors', name: 'Error Archive', summary: 'Why WA, TLE, RTE, MLE and CE happen and how to prevent them.', part: 5, access: 'public' },
  { path: '/understand', name: 'Problem Understanding', summary: 'Break down a statement and get hints one level at a time.', part: 5, access: 'user' },
  { path: '/teams', name: 'Team Builder', summary: 'Find teammates whose strengths complement yours.', part: 6, access: 'user' },
  { path: '/telegram', name: 'Telegram Daily Bot', summary: 'One problem a day, matched to your level.', part: 7, access: 'user' },
  { path: '/coach', name: 'Coach Dashboard', summary: 'Roster, attendance and who needs help.', part: 8, access: 'coach' },
  { path: '/team-management', name: 'Team Management', summary: 'Register teams, assign coaches and manage members.', part: 8, access: 'coach' },
  { path: '/visualizer', name: 'Algorithm Visualizer', summary: 'Step through sorting, search and graph algorithms.', part: 8, access: 'public' },
  { path: '/arena', name: 'Contest Arena', summary: 'Internal contests with live ICPC standings.', part: 9, access: 'user' },
]
