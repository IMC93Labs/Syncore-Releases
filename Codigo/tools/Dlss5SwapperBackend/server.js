'use strict';
// Bounded newline JSON, sequential requests, stdout reserved for protocol.
module.exports = function serve(dispatch) {
  let pending = '', queue = Promise.resolve();
  process.stdin.setEncoding('utf8');
  function reply(value) { process.stdout.write(JSON.stringify(value) + '\n'); }
  function line(text) {
    queue = queue.then(async () => {
      let request;
      try {
        request = JSON.parse(text);
        if (!Number.isSafeInteger(request.id) || request.protocol !== 1 || typeof request.method !== 'string' ||
          (request.args !== undefined && (!request.args || typeof request.args !== 'object' || Array.isArray(request.args))))
          throw Object.assign(Error('Invalid request/protocol'), { code: 'InvalidRequest' });
        reply({ id: request.id, protocol: 1, result: await dispatch(request.method, request.args) });
      } catch (error) {
        reply({ id: request?.id ?? null, protocol: 1, error: { code: error.code || 'BackendError', message: String(error.message).slice(0, 2048) } });
      }
    });
  }
  process.stdin.on('data', chunk => {
    pending += chunk;
    if (Buffer.byteLength(pending) > 1024 * 1024) { process.stderr.write('RequestTooLarge\n'); process.exit(2); }
    let at;
    while ((at = pending.indexOf('\n')) >= 0) { line(pending.slice(0, at)); pending = pending.slice(at + 1); }
  });
  process.stdin.on('end', () => { if (pending.trim()) line(pending); queue.then(() => process.exit(0)); });
};
