import { randomBytes } from 'node:crypto'
import { readFileSync, writeFileSync } from 'node:fs'

const template = readFileSync('.env.example', 'utf8')
const local = template.replace(/^(DB_PASSWORD|S3_SECRET)=$/gm,
  (_, name) => name + '=' + randomBytes(24).toString('hex'))
writeFileSync('.env', local, { flag: 'wx', mode: 0o600 })
