/** Reads a server-sent event stream to its end and passes on the data of each event. Comments are skipped. */
export async function readEventStream(response: Response, onData: (data: string) => void) {
  if (!response.body) throw new Error('The event stream was not available.');

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  let finished = false;

  while (!finished) {
    const { done, value } = await reader.read();
    finished = done;
    buffer += decoder.decode(value, { stream: !done });
    const frames = buffer.split('\n\n');
    buffer = done ? '' : frames.pop() || '';
    frames.forEach(frame => {
      const data = frame.split('\n').filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart()).join('\n');
      if (data) onData(data);
    });
  }
}
