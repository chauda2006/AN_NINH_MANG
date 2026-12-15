// FileGuard recovery service. Deploy as the owner with access for Anyone.
// Only the fixed recovery message can be sent. No caller-supplied subject, text or URL.
const SERVICE = 'fileguard-recovery-v1';
const MINUTE = 60000;

function reply_(status, challenge) {
  return ContentService.createTextOutput(JSON.stringify({service: SERVICE, status, challenge}))
    .setMimeType(ContentService.MimeType.JSON);
}

function doGet() {
  return reply_(200);
}

function doPost(e) {
  const raw = e && e.postData && e.postData.contents;
  if (!raw || raw.length > 1024) return reply_(400);
  let input;
  try { input = JSON.parse(raw); } catch (_) { return reply_(400); }
  if (!input) return reply_(400);
  try {
    if (input.action === 'request') return issue_(input.email);
    if (input.action === 'verify') return verify_(input.challenge, input.code);
    return reply_(400);
  } catch (_) {
    return reply_(503);
  }
}

function hex_(bytes) {
  return bytes.map(b => (b & 255).toString(16).padStart(2, '0')).join('');
}

function hash_(value) {
  return hex_(Utilities.computeDigest(Utilities.DigestAlgorithm.SHA_256, value, Utilities.Charset.UTF_8));
}

function randomCode_() {
  // Use 24 random bits before the UUID version field. Reject the incomplete last range.
  let n;
  do { n = parseInt(Utilities.getUuid().slice(0, 6), 16); } while (n >= 16000000);
  return String(n % 1000000).padStart(6, '0');
}

function issue_(email) {
  if (typeof email !== 'string' || email.length > 74 || email.includes('..') || /[\r\n]/.test(email) ||
      !/^[a-z0-9]+(?:\.[a-z0-9]+)*(?:\+[a-z0-9._-]+)?@gmail\.com$/.test(email)) return reply_(400);
  const mailbox = hash_(email.split('@')[0].split('+')[0].replace(/\./g, ''));
  const lock = LockService.getScriptLock();
  if (!lock.tryLock(3000)) return reply_(429);
  const props = PropertiesService.getScriptProperties();
  try {
    const now = Date.now();
    const records = props.getProperties();
    let recent = 0;
    let total = 0;
    for (const key of Object.keys(records)) {
      if (!key.startsWith('fg:')) continue;
      const item = JSON.parse(records[key]);
      if (item.until <= now) { props.deleteProperty(key); continue; }
      if (!key.startsWith('fg:rate:')) continue;
      total++;
      if (item.mailbox === mailbox && item.at > now - 60 * MINUTE) {
        recent++;
        if (item.at > now - MINUTE) return reply_(429);
      }
    }
    if (recent >= 5 || total >= 90 || MailApp.getRemainingDailyQuota() < 1) return reply_(429);
    props.setProperty('fg:rate:' + Utilities.getUuid(),
      JSON.stringify({mailbox, at: now, until: now + 24 * 60 * MINUTE}));
  } finally { lock.releaseLock(); }

  const challenge = hash_(Utilities.getUuid() + Utilities.getUuid() + Utilities.getUuid());
  const code = randomCode_();
  const key = 'fg:otp:' + hash_(challenge);
  props.setProperty(key, JSON.stringify({digest: hash_(challenge + code), attempts: 5, until: Date.now() + 5 * MINUTE}));
  try {
    MailApp.sendEmail({
      to: email,
      name: 'FileGuard',
      subject: 'Mã đặt lại mật khẩu FileGuard',
      body: 'Mã xác nhận của bạn là ' + code + '.\n\n' +
        'Mã chỉ dùng một lần trong 5 phút trên máy đã yêu cầu. Không chia sẻ mã này với bất kỳ ai.\n\n' +
        'Nếu bạn không yêu cầu đặt lại mật khẩu, hãy bỏ qua thư này.'
    });
  } catch (_) {
    props.deleteProperty(key);
    return reply_(503);
  }
  return reply_(200, challenge);
}

function verify_(challenge, code) {
  if (typeof challenge !== 'string' || !/^[a-f0-9]{64}$/.test(challenge) ||
      typeof code !== 'string' || !/^[0-9]{6}$/.test(code)) return reply_(400);
  const lock = LockService.getScriptLock();
  if (!lock.tryLock(3000)) return reply_(503);
  try {
    const props = PropertiesService.getScriptProperties();
    const key = 'fg:otp:' + hash_(challenge);
    const raw = props.getProperty(key);
    if (!raw) return reply_(400);
    const item = JSON.parse(raw);
    const digest = hash_(challenge + code);
    let diff = 0;
    for (let i = 0; i < digest.length; i++) diff |= item.digest.charCodeAt(i) ^ digest.charCodeAt(i);
    const expired = item.until <= Date.now();
    if (expired || !diff || --item.attempts <= 0) props.deleteProperty(key);
    else props.setProperty(key, JSON.stringify(item));
    return reply_(!expired && !diff ? 204 : 400);
  } finally { lock.releaseLock(); }
}
