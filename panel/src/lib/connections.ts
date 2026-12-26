// Connections that stay open: a socket and the channel between the windows of the browser. The
// browser's own are the default; a story or a test gives its own to the panel. After `close` a listener hears nothing more.

export interface Connection {
  close(): void;
}

export interface SocketListener {
  opened(): void;
  message(data: string | Uint8Array): void;
  closed(): void;
}

export interface Socket extends Connection {
  /** Sends nothing while the socket is not open. */
  send(data: string | Uint8Array<ArrayBuffer>): void;
}

export interface Channel extends Connection {
  post(message: object): void;
}

export interface Connections {
  socket(path: string, listener: SocketListener): Socket;
  channel(name: string, onmessage: (message: unknown) => void): Channel;
}

export const browserConnections: Connections = {
  socket(path, listener) {
    const url = new URL(path, location.href);
    url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url);
    socket.binaryType = "arraybuffer";
    socket.onopen = () => listener.opened();
    socket.onmessage = ({ data }: MessageEvent<string | ArrayBuffer>) => listener.message(typeof data === "string" ? data : new Uint8Array(data));
    socket.onclose = () => listener.closed();
    return {
      send(data) {
        if (socket.readyState === WebSocket.OPEN) socket.send(data);
      },
      close() {
        socket.onopen = socket.onmessage = socket.onclose = null;
        socket.close();
      },
    };
  },

  channel(name, onmessage) {
    const channel = new BroadcastChannel(name);
    channel.onmessage = (event) => onmessage(event.data);
    return { post: (message) => channel.postMessage(message), close: () => channel.close() };
  },
};
