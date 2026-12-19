// Load test for the plan: login, problem list, dashboard. Run: k6 run -e BASE_URL=... -e EMAIL=... -e PASSWORD=... scripts/k6/load.js
// Not run yet. It needs the CSRF token flow, so the login request first asks for one.
import http from 'k6/http'
import { check, sleep } from 'k6'

export const options = {
  stages: [{ duration: '30s', target: 20 }, { duration: '1m', target: 20 }, { duration: '10s', target: 0 }],
  thresholds: { http_req_failed: ['rate<0.01'], http_req_duration: ['p(95)<800'] },
}

const base = __ENV.BASE_URL || 'http://localhost:8080'

export default function () {
  const jar = http.cookieJar()
  const csrf = http.get(`${base}/api/auth/csrf`).json('token')
  const login = http.post(
    `${base}/api/auth/login`,
    JSON.stringify({ email: __ENV.EMAIL, password: __ENV.PASSWORD }),
    { headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf } },
  )
  check(login, { 'login ok': (r) => r.status === 200 || r.status === 204 })

  check(http.get(`${base}/api/problems?pageSize=20`), { 'problems ok': (r) => r.status === 200 })
  check(http.get(`${base}/api/progress`), { 'progress ok': (r) => r.status === 200 })
  jar.clear(base)
  sleep(1)
}
