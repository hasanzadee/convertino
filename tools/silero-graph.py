# Writes src/Convertino.Core/Services/silero-cis.graph: Silero TTS v5 CIS (a TorchScript file, MIT) as an ONNX graph for
# ONNX Runtime. Not one weight is in it: each is a reference to its place in the original file, which the app downloads
# as it is. Compares the result with the original on the way. Only needed again for another version of the voice.
#   pip install torch onnx onnxruntime numpy
#   python tools/silero-graph.py v5_cis_base.pt silero-cis.graph <name of the downloaded file in the app>
import torch, sys, onnx, zipfile, numpy as np, time
import torch.nn.functional as F
src, dst = sys.argv[1], sys.argv[2]
jit = torch.jit.load(src, map_location='cpu').eval()
P = {n: t for n, t in list(jit.named_parameters()) + list(jit.named_buffers())}

S = {n: tuple(int(x) for x in t.shape) for n, t in P.items()}
def K(n): return S[n][2] // 2

class Net(torch.nn.Module):
    def __init__(s):
        super().__init__()
        for n, t in P.items(): s.register_buffer(n.replace('.', '__'), t.detach().clone())
        s.heads = {}
    def p(s, n): return getattr(s, n.replace('.', '__'))
    def norm(s, x, n):
        return F.layer_norm(x, (S[n + '.weight'][0],), s.p(n + '.weight'), s.p(n + '.bias'), 1e-5 if 'backbone' not in n else 1e-6)
    def block(s, x, n, pitch):
        w, b = s.p(n + '.self_attn.in_proj_weight'), s.p(n + '.self_attn.in_proj_bias')
        d = S[n + '.self_attn.in_proj_weight'][1]; h = HEADS[n]
        qkv = torch.matmul(x, w.t()) + b
        T = x.shape[1]
        qkv = qkv.reshape(1, -1, 3, h, d // h).permute(2, 0, 3, 1, 4)
        a = torch.softmax(torch.matmul(qkv[0], qkv[1].transpose(2, 3)) / (d // h) ** .5, -1)
        o = torch.matmul(a, qkv[2]).permute(0, 2, 1, 3).reshape(1, -1, d)
        o = torch.matmul(o, s.p(n + '.self_attn.out_proj.weight').t()) + s.p(n + '.self_attn.out_proj.bias')
        x = s.norm(x + o, n + '.norm1').transpose(1, 2)
        c1, c2 = s.p(n + '.conv1.weight'), s.p(n + '.conv2.weight')
        y = F.conv1d(x, c1, s.p(n + '.conv1.bias'), padding=K(n + '.conv1.weight'))
        y = F.conv1d(torch.relu(y), c2, s.p(n + '.conv2.bias'), padding=K(n + '.conv2.weight'))
        if pitch: y = torch.relu(y); x = x + y + y
        else: x = x + y
        return s.norm(x.transpose(1, 2), n + '.norm2')
    def pos(s, x, n):
        pe = s.p(n + '.pos_encoder.pe')
        return x + s.p(n + '.pos_encoder.scale') * pe[:x.shape[1]].transpose(0, 1)
    def fwd(s, x, n, pitch):
        x = s.pos(x, n)
        for i in range(4): x = s.block(x, f'{n}.layers.{i}', pitch)
        return s.norm(x, n + '.norm')
    def series(s, ids, sp, n):
        x = F.embedding(ids, s.p(n + '.embedding.weight')) + F.embedding(sp, s.p(n + '.speaker_embedding.weight')).unsqueeze(1)
        x = s.fwd(x, n + '.transformer', PITCH[n])
        return torch.matmul(x, s.p(n + '.lin.weight').t()) + s.p(n + '.lin.bias')
    def forward(s, ids, sp, speed):
        dur = torch.exp(s.series(ids, sp, 'dur_predictor.dur_pred')).squeeze(-1).squeeze(0) - 1
        dur = torch.round(dur)
        dur = torch.cat([torch.clamp(dur[:1], max=5.), dur[1:]])
        dur = torch.clamp(torch.round(dur / speed), min=0.)
        pitch = s.series(ids, sp, 'pitch_predictor.pitch_pred').transpose(1, 2)
        n = 'mel_encoder'
        enc = s.fwd(F.embedding(ids, s.p(n + '.embedding.weight')), n + '.encoder', False) + F.embedding(sp, s.p(n + '.speaker_embedding.weight')).unsqueeze(1)
        if ART: enc = enc + s.p(n + '.articulation_embedding.weight')[0]
        pw = s.p(n + '.pitch_proj.weight')
        enc = enc + F.conv1d(pitch, pw, s.p(n + '.pitch_proj.bias'), padding=K(n + '.pitch_proj.weight')).transpose(1, 2) * STR
        # every symbol as long as it sounds
        end = torch.cumsum(dur, 0)
        frames = torch.arange(end[-1].to(torch.int64)).to(torch.float32)
        at = (frames.unsqueeze(1) >= end.unsqueeze(0)).to(torch.int64).sum(1)
        x = enc.index_select(1, at)
        # hourglass
        n = 'mel_decoder.decoder'
        L = x.shape[1]
        x = s.block(s.pos(x, n), n + '.pre_vanilla_layers.0', False)
        x = torch.cat([x, torch.zeros(1, 3, x.shape[2])], 1)
        x = x[:, :(L + 2) // 3 * 3]
        d = F.avg_pool1d(x.transpose(1, 2), 3, 3).transpose(1, 2)
        d = s.block(d, n + '.shorten_layers.1', False)
        up = (torch.matmul(d, s.p(n + '.upsample.proj.weight').t()) + (s.p(n + '.upsample.proj.bias') if n + '.upsample.proj.bias' in P else 0)).reshape(1, -1, 192 if False else S['mel_decoder.lin.weight'][1])
        x = (up + x)[:, :L]
        x = s.norm(s.block(x, n + '.post_vanilla_layers.0', False), n + '.norm')
        mel = (torch.matmul(x, s.p('mel_decoder.lin.weight').t()) + s.p('mel_decoder.lin.bias')).transpose(1, 2)
        n = 'vocoder.backbone'
        w = s.p(n + '.embed.weight')
        x = F.conv1d(mel, w, s.p(n + '.embed.bias'), padding=K(n + '.embed.weight'))
        x = s.norm(x.transpose(1, 2), n + '.norm').transpose(1, 2)
        for i in range(8):
            b = f'{n}.convnext.{i}'
            y = F.conv1d(x, s.p(b + '.dwconv.weight'), s.p(b + '.dwconv.bias'), padding=3, groups=512).transpose(1, 2)
            y = s.norm(y, b + '.norm')
            y = torch.matmul(y, s.p(b + '.pwconv1.weight').t()) + s.p(b + '.pwconv1.bias')
            y = torch.matmul(F.gelu(y, approximate=GELU), s.p(b + '.pwconv2.weight').t()) + s.p(b + '.pwconv2.bias')
            x = x + (s.p(b + '.gamma') * y).transpose(1, 2)
        x = s.norm(x.transpose(1, 2), n + '.final_layer_norm')
        x = torch.matmul(x, s.p('vocoder.head.out.weight').t()) + s.p('vocoder.head.out.bias')
        # 24 kHz is plenty for a voice: the upper half of the spectrum isn't worked out any further
        mag, ph = torch.exp(x[0, :, :601]).clamp(max=100.), x[0, :, 1201:1802]
        return mag * torch.cos(ph), mag * torch.sin(ph)

HEADS = {}
def walk(m, n):
    for k, c in m.named_children():
        q = (n + '.' + k) if n else k
        if k == 'self_attn': HEADS[n] = c.num_heads
        walk(c, q)
walk(jit, '')
def get(n):
    m = jit
    for k in n.split('.'): m = getattr(m, k)
    return m
PITCH = {n: get(n + '.transformer.layers.0').pitch_pred for n in ('dur_predictor.dur_pred', 'pitch_predictor.pitch_pred')}
ART, STR = jit.mel_encoder.articulation_emb, jit.mel_encoder.pitch_strength
print('heads', set(HEADS.values()), 'pitch', PITCH, 'art', ART, 'strength', STR)
print('eps', get('mel_encoder.encoder.norm').eps, get('vocoder.backbone.norm').eps, 'gelu', getattr(get('vocoder.backbone.convnext.0.act'), 'approximate', None))
GELU = getattr(get('vocoder.backbone.convnext.0.act'), 'approximate', 'none')
print('use_linear', get('mel_encoder.encoder.layers.0').use_linear, 'enc pitch', get('mel_encoder.encoder.layers.0').pitch_pred, [get(f'mel_decoder.decoder.{x}').pitch_pred for x in ('pre_vanilla_layers.0', 'shorten_layers.1', 'post_vanilla_layers.0')], 'shorten', get('mel_decoder.decoder').shorten_factor, 'pe', P['mel_encoder.encoder.pos_encoder.pe'].shape)

sym = {c: i for i, c in enumerate("_|~!'+,-.:;?hабвгдежзийклмнопрстуфхцчшщъыьэюяёєіїјўґғҕҗҙқҝҡңҥҫүұҳҷҹһӑӗәӝӟӣӥӧөӯӱӳӵӏ—… ")}
assert sym[' '] == 84 and sym['а'] == 13
text = 'һава чох ҝөзәлдир, биз чаја ҝедирик.'
ids = torch.tensor([[1] + [sym[c] for c in text] + [2]])
sp = torch.tensor([19])
net = Net().eval()
def istft(re, im, n, hop, win):
    fr = np.fft.irfft(re + 1j * im, n, axis=1) * win
    out = np.zeros(hop * (len(fr) - 1) + n); env = out.copy()
    for i, f in enumerate(fr): out[i * hop:i * hop + n] += f; env[i * hop:i * hop + n] += win ** 2
    pad = (n - hop) // 2
    return out[pad:-pad] / env[pad:-pad]
with torch.no_grad():
    t = time.time(); a = jit(ids, sp)[0].numpy(); print('jit', a.shape, time.time() - t)
    re, im = net(ids, sp, torch.tensor([1.]))
w48 = P['vocoder.head.istft.window'].numpy()
b = istft(re.numpy(), im.numpy(), 1200, 300, w48[::2])
# what the original holds below 12 kHz
fa = np.fft.rfft(a); keep = len(b) // 2 + 1; a24 = np.fft.irfft(fa[:keep], len(b)) / 2
s = slice(600, -600)
print('mine', b.shape, 'corr', np.corrcoef(a24[s], b[s])[0, 1], 'ratio', np.abs(b).max() / np.abs(a24).max())

torch.onnx.export(net, (ids, sp, torch.tensor([1.])), dst + '.full', input_names=['ids', 'speaker', 'speed'], output_names=['re', 'im'], dynamic_axes={'ids': {1: 'n'}, 're': {0: 'f'}, 'im': {0: 'f'}}, opset_version=17, do_constant_folding=False, dynamo=False)
m = onnx.load(dst + '.full')

# where each tensor lies in the archive (stored, not packed)
raw = open(src, 'rb').read()
where = {}
z = zipfile.ZipFile(src)
for e in z.infolist():
    if e.compress_type != 0 or '/data/' not in e.filename: continue
    o = e.header_offset; o += 30 + int.from_bytes(raw[o + 26:o + 28], 'little') + int.from_bytes(raw[o + 28:o + 30], 'little')
    where.setdefault(raw[o:o + e.file_size], o)
import os
left = 0
for t in m.graph.initializer:
    d = onnx.numpy_helper.to_array(t).tobytes()
    if len(d) < 64 and d not in where: left += len(d); continue
    o = where.get(d)
    if o is None:
        # part of a bigger storage
        k = raw.find(d)
        assert k >= 0, (t.name, t.dims)
        o = k
    t.ClearField('raw_data'); t.ClearField('float_data'); t.data_location = onnx.TensorProto.EXTERNAL
    del t.external_data[:]
    for k, v in (('location', os.path.basename(sys.argv[3])), ('offset', str(o)), ('length', str(len(d)))):
        x = t.external_data.add(); x.key = k; x.value = v
m.doc_string = 'Silero TTS v5 CIS base, (c) Silero Team, MIT. The weights stay in the original file.'
m.producer_name = 'convertino'
for n in m.graph.node: n.doc_string = ''
open(dst, 'wb').write(m.SerializeToString())
print('graph', os.path.getsize(dst), 'kept inside', left, 'nodes', len(m.graph.node))
import onnxruntime as ort
os.remove(dst + '.full')
se = ort.InferenceSession(dst)
t = time.time(); r = se.run(None, {'ids': ids.numpy(), 'speaker': sp.numpy(), 'speed': np.array([1.], np.float32)}); print('ort', time.time() - t)
c = istft(r[0], r[1], 1200, 300, w48[::2]); print('ort corr', np.corrcoef(c[s], b[s])[0, 1], c.shape)
np.save(dst + '.window.npy', w48)
print('window hann periodic err', np.abs(w48 - (0.5 - 0.5 * np.cos(2 * np.pi * np.arange(2400) / 2400))).max())
