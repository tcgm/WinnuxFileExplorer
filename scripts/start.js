const { execSync } = require('child_process');

const project =
  process.platform === 'win32'
    ? 'src/FileSurfer.Windows/FileSurfer.Windows.csproj'
    : 'src/FileSurfer.Linux/FileSurfer.Linux.csproj';

execSync(`dotnet run --project ${project}`, { stdio: 'inherit' });
