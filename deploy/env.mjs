// Writes deploy/.env and deploy/backup.passphrase with new random secrets. It never overwrites either file.
// Usage: node deploy/env.mjs logicmaple.example [acme-email]
import { randomBytes } from 'node:crypto'
import { writeFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const [host, email] = process.argv.slice(2)
if (!host || !/^[a-z0-9.-]+$/i.test(host)) throw new Error('Give the public host name, for example logicmaple.example')
const secret = () => randomBytes(24).toString('hex')
const at = name => fileURLToPath(new URL(name, import.meta.url))
const values = {
  PUBLIC_HOST: host, PUBLIC_ORIGIN: 'https://' + host, TLS_ISSUER: email || 'internal', APP_ENVIRONMENT: 'Production',
  BIND_ADDRESS: email ? '0.0.0.0' : '127.0.0.1', API_REPLICAS: '2',
  DB_OWNER_PASSWORD: secret(), DB_APP_PASSWORD: secret(), REDIS_PASSWORD: secret(),
  // Every gate starts closed. Open one only after its row in deploy/readiness.md says GO.
  GATE_TOOL_RELEASE: 'false', GATE_INVOICE_PAYMENT: 'false', GATE_DOWNLOADS: 'false', GATE_PROJECT_HANDOVER: 'false',
}
writeFileSync(at('.env'), Object.entries(values).map(([k, v]) => k + '=' + v).join('\n') + '\n', { flag: 'wx', mode: 0o600 })
writeFileSync(at('backup.passphrase'), secret(), { flag: 'wx', mode: 0o600 })
console.log('Wrote deploy/.env and deploy/backup.passphrase. Keep a copy of the passphrase somewhere other than the backups.')
