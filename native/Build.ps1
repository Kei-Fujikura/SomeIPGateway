# Run from the repository in PowerShell 7 after preparing the two source trees (README.md).
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $deps=(Resolve-Path 'out/deps').Path.Replace('\','/')
    $boost="$deps/boost_1_85_0"
    if (!(Test-Path "$boost/stage/lib/libboost_thread-vc143-mt-x64-1_85.lib")) {
        $vs= & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (!$vs) { throw 'Install MSVC v143 first' }
        Push-Location $boost
        try {
            & .\bootstrap.bat vc143
            if ($LASTEXITCODE) {throw 'Boost bootstrap failed'}
            $setup=$vs.Replace('\','/')+'/VC/Auxiliary/Build/vcvarsall.bat'
            ('using msvc : 14.3 : : <setup>"'+$setup+'" ;') | Set-Content project-config.jam -Encoding ascii
            & .\b2.exe -j4 --reconfigure toolset=msvc-14.3 architecture=x86 address-model=64 variant=release link=static runtime-link=shared threading=multi define=_WIN32_WINNT=0x0600 --with-filesystem --with-thread --with-system stage
            if ($LASTEXITCODE) {throw 'Boost build failed'}
        } finally {Pop-Location}
    }
    cmake -S out/deps/vsomeip -B out/deps/build -G "Visual Studio 17 2022" -A x64 "-DBOOST_ROOT=$boost" "-DBOOST_LIBRARYDIR=$boost/stage/lib" -DBoost_USE_STATIC_LIBS=ON -DBoost_NO_BOOST_CMAKE=ON -DDISABLE_DLT=ON "-DCMAKE_CXX_FLAGS=/DBOOST_ALL_NO_LIB /bigobj /utf-8"
    if ($LASTEXITCODE) {throw 'vSomeIP configure failed'}
    cmake --build out/deps/build --config Release --target vsomeip3-cfg vsomeip3-sd --parallel 4
    if ($LASTEXITCODE) {throw 'vSomeIP build failed'}
    cmake -S native -B out/deps/fixture -A x64 "-DDEPS=$deps"
    if ($LASTEXITCODE) {throw 'Fixture configure failed'}
    cmake --build out/deps/fixture --config Release
    if ($LASTEXITCODE) {throw 'Fixture build failed'}
    Copy-Item out/deps/build/Release/*.dll -Destination out/deps/fixture/Release/
    Copy-Item native/*.json out/deps/fixture/Release/
    $env:VSOMEIP_FIXTURE=(Resolve-Path out/deps/fixture/Release).Path
    dotnet test tests/ServerTests -c Release --filter FullyQualifiedName~VsomeipEcho
    if ($LASTEXITCODE) {throw 'Interop failed'}
} finally {Pop-Location}
