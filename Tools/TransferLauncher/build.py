"""Build a portable Windows .NET Framework 4.8 executable with a pinned exporter."""
from pathlib import Path
import hashlib, json, os, re, subprocess, sys, tempfile, zipfile

here = Path(__file__).resolve().parent
def build(bundle, logo, output, test=False):
    with zipfile.ZipFile(bundle) as z:
        package = json.loads(z.read('package.json'))
        marker = z.read('Editor/LanTransfer/TransferReview.cs')
        if package['name'] != 'com.vrvlog.liltoon-vrm-exporter' or not package.get('vrvlogCloudTransfer') or b'-vrvlogTransferReview=' not in marker:
            raise ValueError('A transfer-capable package is required')
        if z.testzip() is not None:
            raise ValueError('Unreadable exporter archive')
    version = package['version']
    if not re.fullmatch(r'\d+\.\d+\.\d+(-muse\.\d+)?',version):
        raise ValueError('Unexpected version')
    digest = hashlib.sha256(bundle.read_bytes()).hexdigest()
    sdk = subprocess.check_output(['dotnet','--list-sdks'],text=True).strip().splitlines()[-1]
    compiler = Path(sdk.split('[',1)[1].rstrip(']')) / sdk.split()[0] / 'Roslyn/bincore/csc.dll'
    framework = Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319'
    refs = 'mscorlib System System.Core System.Drawing System.Windows.Forms System.Web.Extensions System.IO.Compression System.IO.Compression.FileSystem System.Net.Http System.Xml'
    code = ['Project.cs','Packages.cs','Installer.cs','Preparation.cs','Window.cs']
    if test: code.append('Tests.cs')
    output.parent.mkdir(exist_ok=True, parents=True)
    with tempfile.TemporaryDirectory() as tmp:
        src = Path(tmp)/'Bundle.cs'
        src.write_text('namespace VRVlog.Transfer { internal static class Bundle { public const string Version = "'+version+'", Hash = "'+digest+'"; } }',encoding='utf8')
        subprocess.run(['dotnet',str(compiler),'/nologo','/utf8output','/codepage:65001','/nostdlib+','/optimize+',
                        '/langversion:latest','/platform:x64','/deterministic+','/target:'+('exe' if test else 'winexe'),
                        '/main:VRVlog.Transfer.'+('Tests' if test else 'Window'),
                        '/win32manifest:'+str(here/'launcher.manifest'),
                        '/out:'+str(output),'/resource:'+str(bundle)+',Exporter.zip','/resource:'+str(logo)+',Logo.png',
                        *['/reference:'+str(framework/(lib+'.dll')) for lib in refs.split()],
                        *[str(here/f) for f in code],str(src)],check=True)
    print(output.name,output.stat().st_size,version,hashlib.sha256(output.read_bytes()).hexdigest())

if __name__ == '__main__':
    if len(sys.argv) not in (4,5) or (len(sys.argv)==5 and sys.argv[4]!='--tests'):
        sys.exit('python build.py <exporter.zip> <wordmark.png> <output.exe> [--tests]')
    build(*(Path(f).resolve() for f in sys.argv[1:4]),test=len(sys.argv)==5)
