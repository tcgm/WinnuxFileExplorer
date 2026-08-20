// Runs a bash script, resolving a real bash explicitly on Windows instead of trusting
// whatever `bash` PATH lookup finds. Plain `bash` on Windows often resolves to
// C:\Windows\system32\bash.exe — the legacy WSL launcher — ahead of Git Bash, which fails
// with "execvpe(/bin/bash) failed" unless a full WSL distro (not Docker Desktop's internal
// one) is installed and set as default. Git Bash is what these scripts are written for.
const { spawnSync } = require('child_process');
const fs = require('fs');
const path = require('path');

function findGitBash() {
  const candidates = [
    process.env.ProgramFiles && path.join(process.env.ProgramFiles, 'Git', 'bin', 'bash.exe'),
    process.env['ProgramFiles(x86)'] &&
      path.join(process.env['ProgramFiles(x86)'], 'Git', 'bin', 'bash.exe'),
    process.env.LOCALAPPDATA &&
      path.join(process.env.LOCALAPPDATA, 'Programs', 'Git', 'bin', 'bash.exe'),
  ].filter(Boolean);

  const found = candidates.find((p) => fs.existsSync(p));
  if (found) return found;

  console.error(
    'Could not find Git Bash (checked:\n  ' +
      candidates.join('\n  ') +
      '\n).\nInstall Git for Windows (https://git-scm.com/install/windows), or set ' +
      'GIT_BASH_PATH to your bash.exe if it lives somewhere else.'
  );
  process.exit(1);
}

function resolveBash() {
  if (process.env.GIT_BASH_PATH) return process.env.GIT_BASH_PATH;
  return process.platform === 'win32' ? findGitBash() : 'bash';
}

const scriptArgs = process.argv.slice(2);
if (scriptArgs.length === 0) {
  console.error('Usage: node scripts/run-bash.js <script.sh> [args...]');
  process.exit(1);
}

const result = spawnSync(resolveBash(), scriptArgs, { stdio: 'inherit' });
if (result.error) throw result.error;
process.exit(result.status ?? 1);
