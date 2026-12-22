"""One-way, review-only-until-confirmed transfer. Standard library, Python 3.10+."""
import base64, getpass, hashlib, json, os, re, secrets, time, unicodedata, webbrowser
from http.server import BaseHTTPRequestHandler, HTTPServer
from urllib.parse import urlencode, urlsplit, parse_qs, quote, urljoin
from urllib.request import build_opener, HTTPRedirectHandler, Request
from urllib.error import HTTPError

SC = 'https://api.soundcloud.com'
SP = 'https://api.spotify.com/v1'
CALLBACK = 'http://127.0.0.1:43817/callback'
class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self,*args): return None
client=build_opener(NoRedirect)

def request(url,auth='',form=None,method=None):
    if urlsplit(url).scheme!='https' or urlsplit(url).netloc not in ('accounts.spotify.com','api.spotify.com','api.soundcloud.com','secure.soundcloud.com'):
        raise ValueError('Unexpected API address')
    headers={'Accept':'application/json'}
    if auth: headers['Authorization']=auth
    data=None if form is None else urlencode(form).encode()
    for attempt in range(3):
        try:
            with client.open(Request(url,data,headers,method=method),timeout=25) as res:
                body=res.read()
                return json.loads(body) if body.strip() else {}
        except HTTPError as err:
            if err.code==429 and attempt<2:
                wait=int(err.headers.get('Retry-After','5'))
                if 0<=wait<=90:
                    time.sleep(wait+1)
                    continue
            if err.code in (301,302,303,307,308) and url.startswith(SC+'/resolve?'):
                dest=urljoin(SC,err.headers.get('Location',''))
                if dest.startswith(SC+'/users/'): return request(dest,auth)
            raise RuntimeError('HTTP %s at %s. Check permissions, credentials and rate limits.'%(err.code,urlsplit(url).netloc)) from None

def profile(raw):
    m=re.fullmatch(r'https://(?:www\.|m\.)?soundcloud\.com/([A-Za-z0-9_-]+)(?:/likes)?/?(?:\?[^#]*)?',raw.strip())
    if not m: raise ValueError('Use https://soundcloud.com/username/likes')
    return 'https://soundcloud.com/'+m[1]

def likes(link,auth):
    user=request(SC+'/resolve?'+urlencode({'url':profile(link)}),auth)
    if user.get('kind')!='user': raise ValueError('Expected a user profile')
    urn=user.get('urn') or 'soundcloud:users:'+str(user['id'])
    if not re.fullmatch(r'soundcloud:users:[0-9]+',urn):raise ValueError('Unexpected user ID')
    url=SC+'/users/'+quote(urn,safe=':')+'/likes/tracks?limit=100&linked_partitioning=true'
    seen=set()
    while url:
        if not url.startswith(SC+'/') or url in seen: raise ValueError('Invalid paging link')
        seen.add(url)
        page=request(url,auth)
        rows=page if isinstance(page,list) else page['collection']
        for row in rows:
            track=row.get('track',row)
            if track and track.get('title'):yield track
        url=None if isinstance(page,list) else page.get('next_href')

def spotify(cid):
    state=secrets.token_urlsafe(32)
    verifier=secrets.token_urlsafe(56)
    challenge=base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
    params=dict(client_id=cid,response_type='code',redirect_uri=CALLBACK,state=state,
                scope='user-library-modify',code_challenge_method='S256',code_challenge=challenge)
    result={}
    class Handler(BaseHTTPRequestHandler):
        def log_message(self,*args):pass
        def do_GET(self):
            uri=urlsplit(self.path)
            q=parse_qs(uri.query)
            if uri.path!='/callback' or q.get('state')!=[state]:
                self.send_error(400);return
            result['code']=q.get('code',[''])[0]
            self.send_response(200);self.send_header('Content-Type','text/plain');self.end_headers()
            self.wfile.write(b'Return to CuteTool. No songs have been saved yet.')
    with HTTPServer(('127.0.0.1',43817),Handler) as server:
        server.timeout=2
        url='https://accounts.spotify.com/authorize?'+urlencode(params)
        if not webbrowser.open(url):print(url)
        deadline=time.monotonic()+180
        while not result and time.monotonic()<deadline:server.handle_request()
    if not result.get('code'):raise RuntimeError('Sign-in cancelled or timed out')
    return 'Bearer '+request('https://accounts.spotify.com/api/token',form=dict(
        client_id=cid,grant_type='authorization_code',code=result['code'],redirect_uri=CALLBACK,code_verifier=verifier))['access_token']

def clean(s):
    return ''.join(c for c in str(s) if not unicodedata.category(c).startswith('C'))[:180]
def norm(s):return ' '.join(re.findall(r'\w+',clean(s).casefold()))
def details(t):
    m=t.get('publisher_metadata') or {}
    title=t['title']
    artist=m.get('artist') or (t.get('user') or {}).get('username','')
    parts=re.split(r'\s+[-–—]\s+',title,maxsplit=1)
    if len(parts)==2: artist,title=parts
    return clean(artist),clean(title),re.sub('[^A-Z0-9]','',str(m.get('isrc') or '').upper())
def match(track,items):
    artist,title,isrc=details(track)
    found={}
    for x in items:
        if not x or not re.fullmatch('spotify:track:[A-Za-z0-9]{22}',x.get('uri','')):continue
        same_code=len(isrc)==12 and isrc==(x.get('external_ids') or {}).get('isrc')
        same_name=norm(title)==norm(x['name']) and norm(artist) in [norm(a['name']) for a in x['artists']]
        secs=abs((track.get('duration') or 0)-(x.get('duration_ms') or 0))
        if same_code or (same_name and track.get('duration') and secs<=3500):found[x['uri']]=x
    return next(iter(found.values())) if len(found)==1 else None
def save(auth,uris):
    for i in range(0,len(uris),40):
        batch=uris[i:i+40]
        request(SP+'/me/library?'+urlencode({'uris':','.join(batch)}),auth,method='PUT')
        print('Saved through track',i+len(batch))
def main():
    print('Public SoundCloud likes to Spotify. No streams or downloads. Only reviewed matches are saved.')
    link=profile(input('SoundCloud profile or likes URL: '))
    print('SoundCloud API app credentials are required. No account passwords.')
    scid=input('SoundCloud client ID: ').strip()
    secret=getpass.getpass('SoundCloud client secret: ')
    auth='Basic '+base64.b64encode((scid+':'+secret).encode()).decode()
    token=request('https://secure.soundcloud.com/oauth/token',auth,{'grant_type':'client_credentials'})['access_token']
    tracks=list(likes(link,'OAuth '+token))
    if not tracks:print('No public liked tracks found.');return
    print(len(tracks),'tracks. Register this Spotify redirect URI:',CALLBACK)
    sp=spotify(input('Spotify client ID: ').strip())
    accepted={}
    for i,t in enumerate(tracks,1):
        a,b,code=details(t)
        queries=(['isrc:'+code] if len(code)==12 else [])+[(a+' '+b)[:160]]
        for query in queries:
            response=request(SP+'/search?'+urlencode(dict(q=query,type='track',limit=5)),sp)
            x=match(t,response['tracks']['items'])
            if x:break
        print(i,clean(t['title']),'=>',clean(x['name']) if x else 'skipped')
        if x:accepted[x['uri']]=x
    if not accepted:print('No unambiguous matches.');return
    print('Review Spotify matches:')
    for i,x in enumerate(accepted.values(),1):print(i,clean(x['artists'][0]['name']),'-',clean(x['name']), 'https://open.spotify.com/track/'+x['uri'].split(':')[-1])
    skip={int(n) for n in input('Numbers to exclude, separated by spaces (Enter for none): ').split()}
    if not skip.issubset(range(1,len(accepted)+1)):raise ValueError('Unknown row. Cancelled.')
    chosen=[u for i,u in enumerate(accepted,1) if i not in skip]
    if chosen and input('Type SAVE to like %d tracks on the signed-in Spotify account: '%len(chosen))=='SAVE':save(sp,chosen)
    else:print('Cancelled.')
if __name__=='__main__':
    try:main()
    except (Exception,KeyboardInterrupt) as exc:print('Stopped:',clean(exc))
    input('Press Enter to close.')
