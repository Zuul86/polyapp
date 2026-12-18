dotnet dev-certs https --check --trust *> $null
if ($LASTEXITCODE -ne 0) {
    dotnet dev-certs https --trust
    exit $LASTEXITCODE
}
exit 0
