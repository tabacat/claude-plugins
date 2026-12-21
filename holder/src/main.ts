import { Holder } from "./holder";
import { alive } from "./lock";
import { RecordStore } from "./record";

export const Version = "1.0.0";

function arg(name: string): string | undefined {
  const i = process.argv.indexOf(name);
  return i >= 0 ? process.argv[i + 1] : undefined;
}

async function main(): Promise<number> {
  if (process.argv.includes("--version")) {
    console.log(`aiflow-holder ${Version}`);
    return 0;
  }
  const home = arg("--home");
  const sid = arg("--sid");
  if (!home || !sid) {
    console.error("usage: aiflow-holder --home <aiflow home> --sid <session id>");
    return 2;
  }
  const store = new RecordStore(home, sid);
  const record = store.read();
  if (!record) {
    console.error(`no session record ${store.path}`);
    return 1;
  }
  const other = record.holder?.pid;
  if (other && other !== process.pid && alive(other)) {
    console.error(`session ${sid} already has a holder (pid ${other})`);
    return 1;
  }
  const holder = new Holder(store);
  const stop = () => void holder.end("signal");
  process.on("SIGTERM", stop);
  process.on("SIGINT", stop);
  await holder.start();
  return -1; // keeps running; the holder exits by itself
}

main().then(
  (code) => {
    if (code >= 0) {
      process.exit(code);
    }
  },
  (e) => {
    console.error(e instanceof Error ? (e.stack ?? e.message) : String(e));
    process.exit(1);
  },
);
