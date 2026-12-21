# Licensed to Elasticsearch B.V under one or more agreements.
# Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information

param(
	[string]$ModulePath = (Join-Path $PSScriptRoot '..\..\.artifacts\elastic-distribution\Elastic.OpenTelemetry.DotNet.psm1')
)

$ErrorActionPreference = 'Stop'
$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
	(Resolve-Path -LiteralPath $ModulePath).ProviderPath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors) {
	throw ($parseErrors | Out-String)
}

# Load only the version functions: importing the installer requires elevation.
foreach ($name in 'Assert-Release-Version', 'Is-Greater-Version') {
	$functions = @($ast.FindAll({
		param($node)
		$node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
	}, $false))
	if ($functions.Count -ne 1) {
		throw "Expected exactly one '$name' function in '$ModulePath'."
	}
	. ([scriptblock]::Create($functions[0].Extent.Text))
}

foreach ($version in '1.8.0', '1.9.0-beta.1') {
	Assert-Release-Version $version
}

foreach ($version in '', 'v1.8.0', 'v1.9.0-beta.1', '1.8', '01.8.0', '1.8.0-') {
	$rejected = $false
	try {
		Assert-Release-Version $version
	}
	catch {
		$rejected = $true
	}
	if (-not $rejected) {
		throw "Assert-Release-Version accepted invalid release tag '$version'."
	}
}

$comparisons = @(
	@('1.9.0', '1.8.0', $true),
	@('1.8.0', '1.8.0', $false),
	@('1.8.0', '1.9.0', $false),
	@('1.9.0', '1.9.0-rc.1', $true),
	@('1.9.0-rc.1', '1.9.0', $false),
	@('1.9.0-rc.2', '1.9.0-rc.1', $true),
	@('1.9.0-rc.1', '1.9.0-rc.2', $false),
	@('1.9.0-rc.1', '1.9.0-beta.2', $true),
	@('1.9.0-beta.2', '1.9.0-rc.1', $false),
	@('1.9.0-rc.1', '1.9.0-rc.1', $false)
)

foreach ($comparison in $comparisons) {
	foreach ($prefix in '', 'v') {
		$newest = $comparison[0]
		$installed = "$prefix$($comparison[1])"
		$expected = $comparison[2]
		$actual = Is-Greater-Version $newest $installed
		if ($actual -ne $expected) {
			throw "Is-Greater-Version '$newest' '$installed' returned '$actual'; expected '$expected'."
		}
	}
}

Write-Host 'Installer version checks passed.'
