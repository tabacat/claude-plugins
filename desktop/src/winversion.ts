// The version resource of a Windows exe takes only up to four integers (a.b.c.d). The app version of a pre-release is
// SemVer <next stable>-<n>.g<sha7> (.github/scripts/app-version.sh), so the shell gets MAJOR.MINOR.PATCH.<n>: it still
// sorts above the previous build of the same pre-release. A stable MAJOR.MINOR.PATCH stays as it is.
const PRERELEASE = /^(\d+\.\d+\.\d+)-(\d+)\.g[0-9a-f]+$/;
const NUMERIC = /^\d+(\.\d+){0,3}$/;

/** The exe version of the app version `version`; throws on a version that has no numeric form. */
export function winVersion(version: string): string {
  if (NUMERIC.test(version)) return version;
  const m = PRERELEASE.exec(version);
  if (m) return `${m[1]}.${m[2]}`;
  throw new Error(`the version "${version}" has no Windows form a.b.c.d`);
}
