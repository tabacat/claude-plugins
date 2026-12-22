// stands for the script of an npm install of the CLI: tells its arguments and exits with an error
process.stdout.write(JSON.stringify(process.argv.slice(2)));
process.stderr.write("bye\n");
process.exitCode = 3;
