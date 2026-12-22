// The build of the panel for the application: dotnet/src/Aiflow.Web/Panel.targets runs it when a file of panel/ has changed.
//   node scripts/build-for-app.ts <file with a line "hash path" for each input>
// It installs the packages when they are not the ones of the lock file, runs `npm run build` and, as the last step, puts the
// list of inputs into dist/.inputs: a build that failed its page check never counts as done.
import { spawnSync } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import path from "node:path";
import { setTimeout as sleep } from "node:timers/promises";

const root = path.join(import.meta.dirname, "..");

interface Package {
  version?: string;
  integrity?: string;
  optional?: boolean;
}
type Packages = Record<string, Package>;

/** npm would install the same packages again. An optional package of another platform is missing in every install. */
export function isInstalled(lock: Packages, installed: Packages): boolean {
  const same = (a: Package, b: Package) => a.version === b.version && a.integrity === b.integrity;
  return Object.entries(installed).every(([name, pack]) => lock[name] && same(lock[name], pack))
    && Object.entries(lock).every(([name, pack]) => name === "" || pack.optional || installed[name]);
}

/** The order of the lines says nothing: MSBuild lists the files in any order. */
export function sameInputs(a: string, b: string): boolean {
  const lines = (text: string) => text.split(/\r?\n/).filter(Boolean).sort().join("\n");
  return lines(a) === lines(b);
}

const readText = (file: string): string | null => (existsSync(file) ? readFileSync(file, "utf8") : null);

function packages(file: string): Packages | null {
  const text = readText(file);
  return text === null ? null : (JSON.parse(text) as { packages: Packages }).packages;
}

const alive = (pid: number): boolean => {
  try {
    process.kill(pid, 0);
    return true;
  } catch (error) {
    return (error as NodeJS.ErrnoException).code === "EPERM";
  }
};

/** One build in a folder at a time: Debug and Release, or two terminals. The lock of a process that is gone does not count. */
export async function locked<T>(folder: string, work: () => T): Promise<T> {
  const owner = path.join(folder, "pid");
  const abandoned = () => {
    const pid = Number(readText(owner));
    // No pid yet: its owner has just made the folder, unless that was long ago.
    return pid ? !alive(pid) : Date.now() - statSync(folder).mtimeMs > 10_000;
  };
  for (;;) {
    try {
      mkdirSync(folder);
      break;
    } catch (error) {
      const { code } = error as NodeJS.ErrnoException;
      // Windows answers EPERM while another process deletes the folder.
      if (code !== "EEXIST" && code !== "EPERM") throw error;
    }
    try {
      if (abandoned()) rmSync(folder, { recursive: true, force: true });
    } catch {
      // The owner is deleting it now.
    }
    await sleep(200);
  }
  try {
    writeFileSync(owner, String(process.pid));
    return work();
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }
}

function run(command: string): void {
  console.log(`> ${command}`);
  const { status, error } = spawnSync(command, { cwd: root, shell: true, stdio: "inherit", env: { ...process.env, NO_COLOR: "1", FORCE_COLOR: undefined } });
  if (error) throw error;
  if (status !== 0) throw new Error(`"${command}" in panel/ exited with ${status}`);
}

function build(inputs: string): void {
  const done = path.join(root, "dist", ".inputs");
  const before = readText(done);
  if (before !== null && sameInputs(before, inputs)) return; // the build that held the lock has made it
  rmSync(done, { force: true });
  const installed = packages(path.join(root, "node_modules", ".package-lock.json"));
  // `npm ci` deletes node_modules under a dev server or a Storybook that runs here: only when it is necessary.
  if (!installed || !isInstalled(packages(path.join(root, "package-lock.json"))!, installed)) run("npm ci --no-audit --no-fund");
  run("npm run build");
  writeFileSync(done, inputs);
}

if (import.meta.main) {
  try {
    const inputs = readFileSync(process.argv[2]!, "utf8");
    await locked(path.join(root, ".build-lock"), () => build(inputs));
  } catch (error) {
    console.error((error as Error).message);
    process.exitCode = 1;
  }
}
