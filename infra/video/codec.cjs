// Single-threaded FFmpeg in WebAssembly. Only the pinned browser glue runs here.
// No host filesystem mounts, URL fetching, or user-supplied command options.
const fs = require('node:fs')
const vm = require('node:vm')
const { once } = require('node:events')
async function main() {
  const poster = Number(process.argv[2])
  if (!Number.isInteger(poster) || poster < 0 || poster >= 600) throw Error('poster')
  const init = vm.runInNewContext(fs.readFileSync(require.resolve('@ffmpeg/core'), 'utf8') + '\ncreateFFmpegCore',
    { window: {}, fetch:async()=>new Response(fs.readFileSync(require.resolve('@ffmpeg/core/wasm')), {headers:{'Content-Type':'application/wasm'}}), TextEncoder, TextDecoder, performance, URL, setTimeout, clearTimeout, crypto })
  const f = await init()
  const parts = []
  let size = 0
  for await (const chunk of process.stdin) {
    size += chunk.length
    if (size > 67108864) throw Error('size')
    parts.push(chunk)
  }
  f.FS.writeFile('input.mp4', Buffer.concat(parts))
  const input = ['-protocol_whitelist', 'file', '-f', 'mov', '-i', 'input.mp4']
  if (f.ffprobe('-v','error','-show_entries','format=duration:stream=width,height,codec_type','-of','json','-o','info.json',...input)) throw Error('probe')
  const info = JSON.parse(f.FS.readFile('info.json',{encoding:'utf8'}))
  const seconds = Number(info.format.duration)
  if (!(seconds > poster && seconds <= 600) || !info.streams.some(s=>s.codec_type==='video') ||
    info.streams.some(s=>s.width>3840 || s.height>2160)) throw Error('bounds')
  function run(...args) {
    f.reset()
    if (f.exec('-v','error',...input,...args)) throw Error('encode')
  }
  run('-ss',String(poster),'-frames:v','1','-vf','scale=640:-2','poster.jpg')
  for (const [height,rate] of [[360,600],[720,1600]]) {
    run('-map','0:v:0','-map','0:a:0?','-t','600','-vf','scale=-2:'+height+',fps=24','-pix_fmt','yuv420p',
      '-c:v','libx264','-preset','ultrafast','-threads','1','-g','96','-sc_threshold','0',
      '-b:v',rate+'k','-maxrate',rate+'k','-bufsize',rate*2+'k','-c:a','aac','-b:a','96k',
      '-f','hls','-hls_time','4','-hls_list_size','0','-hls_playlist_type','vod',
      '-hls_segment_filename',height+'-%03d.ts',height+'.m3u8')
  }
  if (!f.FS.analyzePath('poster.jpg').exists) throw Error('poster')
  for (const name of f.FS.readdir('.').filter(n=>/^(poster\.jpg|(360|720)(\.m3u8|-\d{3}\.ts))$/.test(n))) {
    const bytes = f.FS.readFile(name)
    if (!process.stdout.write(name+' '+bytes.length+'\n')) await once(process.stdout,'drain')
    if (!process.stdout.write(Buffer.from(bytes))) await once(process.stdout,'drain')
  }
}
main().catch(error=>{console.error(error.message);process.exitCode=1})
