"""Explicitly invoked live probe; no credentials or raw responses are logged."""
import asyncio, ctypes, hashlib, json, sys, uuid
from pathlib import Path
from ctypes import wintypes as w
from pip._vendor import requests
sys.modules['requests'] = requests
sys.path.insert(0, sys.argv[1])
from oopz_sdk.auth.api_password_login import login_with_api_password
from oopz_sdk.auth.headers import build_oopz_headers
from oopz_sdk.auth.signer import Signer
from oopz_sdk.client.ws import OopzWSClient
import aiohttp

class Credential(ctypes.Structure):
    _fields_ = [('Flags',w.DWORD),('Type',w.DWORD),('TargetName',w.LPWSTR),('Comment',w.LPWSTR),('Written',w.FILETIME),('BlobSize',w.DWORD),('Blob',ctypes.c_void_p),('Persist',w.DWORD),('AttributeCount',w.DWORD),('Attributes',ctypes.c_void_p),('Alias',w.LPWSTR),('UserName',w.LPWSTR)]

def saved_login(profile):
    target='OopzMoviesPlayer/Oopz/'+hashlib.sha256(str(Path(profile).resolve()).upper().encode()).hexdigest().upper()
    lib=ctypes.WinDLL('advapi32',use_last_error=True)
    lib.CredReadW.argtypes=[w.LPCWSTR,w.DWORD,w.DWORD,ctypes.POINTER(ctypes.POINTER(Credential))]
    lib.CredReadW.restype=w.BOOL
    lib.CredFree.argtypes=[ctypes.c_void_p]
    pointer=ctypes.POINTER(Credential)()
    if not lib.CredReadW(target,1,0,ctypes.byref(pointer)): raise RuntimeError('No saved application credential')
    try:
        item=pointer.contents
        return item.UserName,ctypes.string_at(item.Blob,item.BlobSize).decode('utf-16-le')
    finally: lib.CredFree(pointer)

async def main():
    phone,password=saved_login(sys.argv[2])
    try: login=await asyncio.to_thread(login_with_api_password,phone,password,timeout=20)
    except Exception as error:
        payload=getattr(error,'payload',None)
        print(json.dumps({'phase':'login','ok':False,'type':type(error).__name__,'code':payload.get('code') if isinstance(payload,dict) else None}),flush=True)
        return
    del phone,password
    print('PASS independent password login',flush=True)
    config=login.to_config()
    signer=Signer(config)
    def get(path):
        response=requests.get('https://gateway.oopz.cn'+path,headers={**config.get_headers(),**build_oopz_headers(config,signer,path,'')},timeout=20)
        payload=response.json()
        if response.status_code!=200 or not payload.get('status'): raise RuntimeError('Directory API rejected')
        return payload['data']
    areas=await asyncio.to_thread(get,'/userSubscribeArea/v1/list')
    target=next((area for area in areas if str(area.get('code'))==sys.argv[3]),None)
    if target is None: raise RuntimeError('Requested area not joined')
    info=await asyncio.to_thread(get,'/area/v3/info?area='+target['id'])
    home=info.get('homePageChannelId')
    if not home: raise RuntimeError('Homepage ID missing')
    print('PASS target joined area and homepage resolved by API',flush=True)
    if '--help' not in sys.argv:
        print('LOGIN_AND_DIRECTORY_PROBE_COMPLETE',flush=True)
        return
    import re
    help_text=re.search(r'HelpText = "([^"]+)"',Path('ProjectionCommand.cs').read_text(encoding='utf-8-sig')).group(1)
    sent_id=None
    reply_id=None
    received=False
    done=asyncio.Event()
    def send(text):
        path='/im/session/v2/sendGimMessage'
        message=dict(area=target['id'],channel=home,target='',text=text,content=text,clientMessageId=signer.client_message_id(),timestamp=signer.timestamp_us(),isMentionAll=False,mentionList=[],styleTags=[],referenceMessageId=None,animated=False,displayName='',duration=0,attachments=[])
        body=json.dumps({'message':message},ensure_ascii=False,separators=(',',':'))
        response=requests.post('https://gateway.oopz.cn'+path,headers={**config.get_headers(),**build_oopz_headers(config,signer,path,body)},data=body.encode(),timeout=20)
        payload=response.json()
        if response.status_code!=200 or not payload.get('status'): raise RuntimeError('Send API rejected')
        return str(payload['data']['messageId'])
    async def on_open():
        nonlocal sent_id
        await socket.send_subscribe_area_events([target['id']])
        if sent_id is None:
            await asyncio.sleep(1)
            sent_id=await asyncio.to_thread(send,'%帮助')
            print('PASS help command accepted by exact-ID send API',flush=True)
    async def on_message(raw):
        nonlocal reply_id,received
        envelope=json.loads(raw)
        if envelope.get('event')!=9: return
        body=envelope.get('body',{})
        if isinstance(body,str): body=json.loads(body)
        data=body.get('data',{})
        if isinstance(data,str): data=json.loads(data)
        if (data.get('area'),data.get('channel'))!=(target['id'],home): return
        if str(data.get('messageId'))==sent_id and data.get('text')=='%帮助' and not received:
            received=True
            print('PASS actual homepage help command received over independent WebSocket',flush=True)
            reply_id=await asyncio.to_thread(send,help_text)
            print('PASS help reply accepted by exact-ID send API',flush=True)
        if reply_id and str(data.get('messageId'))==reply_id and data.get('text')==help_text:
            print('PASS actual homepage help reply received over independent WebSocket',flush=True)
            done.set()
    socket=OopzWSClient(config,on_open=on_open,on_message=on_message)
    worker=asyncio.create_task(socket.start())
    try:
        await asyncio.wait_for(done.wait(),45)
        messages=await asyncio.to_thread(get,'/im/session/v2/messageBefore?area='+target['id']+'&channel='+home+'&size=10')
        assert any(str(item.get('messageId'))==reply_id and item.get('text')==help_text for item in messages['messages'])
        print('PASS help reply independently read back from homepage history',flush=True)
    finally:
        await socket.stop()
        await worker

if __name__=='__main__':
    try: asyncio.run(main())
    except Exception as error:
        print(json.dumps({'phase':'probe','ok':False,'type':type(error).__name__}),flush=True)
        sys.exit(1)
