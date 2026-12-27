// Run from the repository root with the directory containing one log per suite.
import { readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'

const dir = process.argv[2]
if (!dir) throw new Error('Specify the directory containing the seven *Bursts.log files')
const read = file => readFileSync(file, 'utf8').trim().split(/\r?\n/)
const key = (method, url) => method + ' ' + url.split('?')[0].replace(/\{[^}]*\}/g, '{}')
const prior = new Map()
for (const line of read('docs/interactive-api-load.csv').slice(1)) {
  const [, , method, url, , p95, , , , result, primary] = line.split(',')
  if (primary === 'yes') prior.set(key(method, url), { p95, result })
}
const cases = []
const selected = new Map()
for (const suite of ['Assignment', 'Merge', 'Interactive', 'Workflow', 'Review', 'Coordination', 'Remaining']) {
  const rows = read(join(dir, suite + 'Bursts.log'))
  if (!rows.some(line => line.includes('=== TEST EXECUTION SUMMARY ===')))
    throw new Error('Missing test summary for ' + suite)
  const counts = { Assignment: 11, Merge: 2, Interactive: 149, Workflow: 31, Review: 12, Coordination: 8, Remaining: 27 }
  if (rows.filter(line => line.includes('[OUTPUT] BURST ')).length !== counts[suite])
    throw new Error('Incomplete burst matrix for ' + suite)
  for (const row of rows) {
    if (row.includes('[OUTPUT] INVALID ')) throw new Error(row)
    if (!row.includes('[OUTPUT] BURST ')) continue
    const match = row.match(/BURST (\w+) (\S+)(?: (POST|PUT|PATCH|DELETE))? p95=([\d.]+) p99=([\d.]+) errors=(\d+) codes=(\S+)/)
    if (!match) throw new Error(row)
    const [, role, path, method = 'GET', p95, p99, errors, codes] = match
    const url = '/api/' + path
    const id = key(method, url)
    const total = codes.split(',').reduce((n, pair) => n + Number(pair.split(':')[1]), 0)
    if (total !== 500) throw new Error('Incomplete request count for ' + id)
    const result = +errors ? 'ERROR' : +p95 < 300 ? 'PASS' : 'OVER'
    const entry = { suite, role: role === 'bench' ? 'speaker' : role, method, url, p95, p99, errors, codes, result, id }
    cases.push(entry)
    if (!selected.has(id)) selected.set(id, entry)
  }
}
if (selected.size !== 219 || [...prior.keys()].some(id => !selected.has(id)))
  throw new Error('Incomplete route coverage. Found ' + selected.size + ' of 219 expected operations')
const lines = ['suite,role,method,request,requests,p95_ms,p99_ms,errors,status_counts,result,primary,previous_p95_ms,previous_result']
for (const e of cases) {
  const baseline = prior.get(e.id)
  lines.push([e.suite, e.role, e.method, e.url, 500, e.p95, e.p99, e.errors, e.codes.replaceAll(',', ' '),
    e.result, selected.get(e.id) === e ? 'yes' : 'no', baseline?.p95, baseline?.result].join(','))
}
writeFileSync('docs/interactive-api-retest.csv', lines.join('\n') + '\n')
for (const group of ['OVER', 'PASS', 'NEW']) {
  const rows = [...selected.values()].filter(e => (prior.get(e.id)?.result ?? 'NEW') === group)
  console.log(group, rows.length, 'passed', rows.filter(e => e.result === 'PASS').length,
    'over', rows.filter(e => e.result === 'OVER').length, 'errors', rows.filter(e => e.result === 'ERROR').length,
    'faster', rows.filter(e => +e.p95 < +prior.get(e.id)?.p95 && !+e.errors).length)
}
for (const e of selected.values()) if (+e.errors) console.log(e.id, e.codes)

