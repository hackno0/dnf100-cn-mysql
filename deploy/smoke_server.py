"""Functional check for one installation created by install_server.py; no credentials are printed."""
import argparse,hashlib,http.client,json,secrets,socket,ssl,struct,subprocess,time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--installation',type=Path,required=True)
p.add_argument('--persistence',action='store_true',help='Restart and inject a transaction failure in this isolated test installation')
a=p.parse_args()
root=a.installation.resolve();installation=json.loads((root/'installation.json').read_text());endpoint=installation['endpoint']
cert=root/'config/server.crt';context=ssl.create_default_context(cafile=str(cert));passed=[]
def check(value,label):
    if not value:raise RuntimeError('FAIL '+label)
    passed.append(label);print('PASS '+label,flush=True)
def exact(stream,count):
    result=b''
    while len(result)<count:
        chunk=stream.recv(count-len(result))
        if not chunk:raise RuntimeError('Unexpected TLS end')
        result+=chunk
    return result
def request(action,**values):
    with socket.create_connection(('127.0.0.1',endpoint['port']),timeout=20) as sock:
        with context.wrap_socket(sock,server_hostname=endpoint['host']) as stream:
            check(hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest().lower()==endpoint['certificateSha256'].lower(),'TLS certificate matches generated installation')
            body=json.dumps({'version':1,'action':action,'pvfSha256':endpoint['pvfSha256'],**values}).encode()
            stream.sendall(struct.pack('<I',len(body))+body);length=struct.unpack('<I',exact(stream,4))[0]
            return json.loads(exact(stream,length))
account='delivery'+secrets.token_hex(4);password=secrets.token_urlsafe(20)
check(not request('register',account='x',password='123')['ok'],'invalid registration is refused')
check(request('register',account=account,password=password)['ok'],'new installation registers an original account')
check(not request('register',account=account,password='different-pass-123')['ok'],'duplicate registration cannot replace password')
check(not request('login',account=account,password='different-pass-123')['ok'],'rejected duplicate leaves original password unchanged')
reply=request('login',account=account,password=password)
check(reply['ok'] and reply['account']==account and 10019 in reply['ports'],'original password opens an actual game session')
check(request('logout',ticket=reply['ticket'])['ok'],'actual player session logs out')
access=json.loads((root/'config/initial-access.json').read_text());gm_port=int(installation['gmUrl'].split(':')[-1].strip('/'))
connection=http.client.HTTPSConnection('127.0.0.1',gm_port,context=context,timeout=20)
connection.request('POST','/api/session',json.dumps({'username':access['username'],'password':access['password']}),
    {'Origin':f'https://127.0.0.1:{gm_port}','Content-Type':'application/json'})
response=connection.getresponse();data=json.loads(response.read());cookie=(response.getheader('Set-Cookie') or '').split(';',1)[0]
check(response.status==200 and data.get('ok') and cookie!='','generated test GM credentials authenticate to existing GM backend')
csrf=data['csrf'];connection.close()
connection=http.client.HTTPSConnection('127.0.0.1',gm_port,context=context,timeout=20)
connection.request('POST','/api/command',json.dumps({'operation':'status','payload':{}}),
    {'Origin':f'https://127.0.0.1:{gm_port}','Content-Type':'application/json','Cookie':cookie,'X-CSRF-Token':csrf})
response=connection.getresponse();data=json.loads(response.read());check(response.status==200 and data.get('ok'),'existing GM command API responds on fresh installation')
connection.close()
if a.persistence:
    # Opt-in test for a newly installed synthetic database, never a live server.
    if installation['prefix']!=str(root):raise RuntimeError('Installation marker mismatch')
    name=installation['name'];container=installation['mysqlContainer']
    def sql(statement):
        result=subprocess.run(['docker','exec','-i',container,'sh','-c',
            'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql -uroot -D "$MYSQL_DATABASE" -N'],
            input=statement,text=True,capture_output=True,check=True)
        return result.stdout.strip()
    concurrent_account='parallel'+secrets.token_hex(4)
    candidates=[secrets.token_urlsafe(20) for _ in range(8)]
    with ThreadPoolExecutor(max_workers=8) as pool:
        results=list(pool.map(lambda value:request('register',account=concurrent_account,password=value),candidates))
    winners=[index for index,result in enumerate(results) if result['ok']]
    check(len(winners)==1,'eight concurrent registrations create exactly one account')
    winner=candidates[winners[0]]
    check(sql("SELECT COUNT(*) FROM cn100_accounts WHERE account_id='"+concurrent_account+"';")=='1',
        'MySQL contains one row for the concurrently registered account')
    rejected_account='rollback'+secrets.token_hex(4)
    sql("CREATE TRIGGER delivery_registration_rollback BEFORE UPDATE ON cn100_world FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic delivery registration failure';")
    try:
        failed=request('register',account=rejected_account,password=password)
        check(not failed['ok'],'transaction failure returns a failed registration')
        check(sql("SELECT COUNT(*) FROM cn100_accounts WHERE account_id='"+rejected_account+"';")=='0',
            'failed registration rolls back the inserted MySQL account')
    finally:sql('DROP TRIGGER delivery_registration_rollback;')
    check(request('register',account=rejected_account,password=password)['ok'],
        'failed registration leaves no in-memory account and succeeds after recovery')
    subprocess.run(['systemctl','restart',name+'.service'],check=True)
    for attempt in range(60):
        try:
            with socket.create_connection(('127.0.0.1',endpoint['port']),timeout=1):pass
            break
        except OSError:time.sleep(1)
    else:raise RuntimeError('The isolated service did not restart')
    for user,value in [(account,password),(concurrent_account,winner),(rejected_account,password)]:
        reply=request('login',account=user,password=value)
        check(reply['ok'] and reply['account']==user,'registered account and original password survive service restart')
        check(request('logout',ticket=reply['ticket'])['ok'],'restarted session logs out')
(root/'smoke-result.json').write_text(json.dumps({'passed':True,'assertions':len(passed),'checks':passed,'syntheticAccount':account},indent=2))
print(json.dumps({'passed':True,'assertions':len(passed),'credentialsPrinted':False}))
