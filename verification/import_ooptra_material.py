"""Copy the authorized upstream compatibility data without logging/decoding it."""
import ast, json, shutil, sys, hashlib
from pathlib import Path
source=Path(sys.argv[1])
target=Path('third_party/Ooptra')
target.mkdir(parents=True,exist_ok=True)
bundle=source/'src/oopz_sdk/auth/_builtin_login_bundle.py'
fields={node.targets[0].id: ast.literal_eval(node.value) for node in ast.parse(bundle.read_text()).body if isinstance(node,ast.Assign)}
(target/'login-material.json').write_text(json.dumps({'signing': ''.join(fields['_CLIENT_SIGNING_KEY_DATA']), 'modulus': ''.join(fields['_CLIENT_PASSWORD_MODULUS_DATA'])}),encoding='utf-8')
shutil.copyfile(source/'LICENSE',target/'LICENSE.txt')
(target/'NOTICE.txt').write_text('Protocol and compatibility material adapted from Eason4869/Ooptra, MIT License.\nSource commit: 079b2b756911b0dff684e2944c28add736f2952d\nComponents: auth/api_password_login.py, auth/headers.py, auth/signer.py, auth/ids.py, auth/_builtin_login_bundle.py, client/ws.py, services/message.py and services/area.py.\nOriginal bundle SHA256: '+hashlib.sha256(bundle.read_bytes()).hexdigest()+'\nNo user credentials or account sessions are included. This is an unofficial compatibility implementation.\n',encoding='utf-8')
print('Upstream compatibility resources and MIT attribution copied; no user data included.')
