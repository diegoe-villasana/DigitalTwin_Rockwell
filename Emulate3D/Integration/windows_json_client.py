"""Windows-side socket transport for the Ubuntu dashboard (WSL interop)."""
import json, socket, sys
request=json.loads(sys.stdin.read())
with socket.create_connection(('127.0.0.1',55001),timeout=3) as sock:
    sock.settimeout(195)
    sock.sendall((json.dumps(request)+'\n').encode())
    with sock.makefile('rb') as stream:
        line=stream.readline(65537)
    if not line.endswith(b'\n') or len(line)>65536:
        raise RuntimeError('Invalid MATLAB response')
    print(json.dumps(json.loads(line)))
