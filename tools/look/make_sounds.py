"""CuteOS sound scheme (original, synthesized here): soft marimba/bell chimes.
Quiet on purpose (peak -16 dBFS) - the owner listens loud on IEMs.
Usage: python3 make_sounds.py OUTDIR
"""
import os, sys, wave
import numpy as np

SR = 44100
PEAK = 10 ** (-16 / 20)
N = {'C5': 523.25, 'D5': 587.33, 'E5': 659.26, 'G5': 783.99, 'A5': 880.0, 'B5': 987.77,
     'C6': 1046.5, 'D6': 1174.66, 'E6': 1318.51, 'G6': 1567.98, 'A6': 1760.0}


def voice(f, dur, amp=1.0, decay=0.22):
    t = np.arange(int(SR * dur)) / SR
    env = lambda tau: np.exp(-t / tau)
    s = (1.00 * np.sin(2 * np.pi * f * t) * env(decay)
         + 0.30 * np.sin(2 * np.pi * f * 1.003 * t) * env(decay)          # gentle chorus
         + 0.28 * np.sin(2 * np.pi * 2 * f * t) * env(decay * 0.55)
         + 0.10 * np.sin(2 * np.pi * 3 * f * t) * env(decay * 0.35)
         + 0.05 * np.sin(2 * np.pi * 4.2 * f * t) * env(decay * 0.2))     # soft mallet tick
    att = int(SR * 0.005)
    s[:att] *= 0.5 - 0.5 * np.cos(np.linspace(0, np.pi, att))
    return amp * s


def seq(notes, total):
    """notes: (name, start s, amp, decay)"""
    out = np.zeros(int(SR * total))
    for name, st, amp, dec in notes:
        v = voice(N[name], total - st, amp, dec)
        i = int(SR * st)
        out[i:i + len(v)] += v[:len(out) - i]
    fade = int(SR * 0.03)
    out[-fade:] *= np.linspace(1, 0, fade)
    return out / np.max(np.abs(out)) * PEAK


SOUNDS = {
    'default.wav':    seq([('G5', 0, 1, .14)], .26),
    'notify.wav':     seq([('C6', 0, 1, .2), ('E6', .07, .9, .2), ('G6', .14, .85, .26)], .62),
    'asterisk.wav':   seq([('E6', 0, 1, .18), ('C6', .09, .8, .24)], .46),
    'exclaim.wav':    seq([('A5', 0, 1, .16), ('A5', .13, .7, .2)], .46),
    'error.wav':      seq([('E5', 0, 1, .18), ('C5', .11, .85, .26)], .5),
    'question.wav':   seq([('D6', 0, 1, .16), ('G6', .09, .85, .22)], .42),
    'connect.wav':    seq([('G5', 0, 1, .16), ('D6', .08, .9, .22)], .4),
    'disconnect.wav': seq([('D6', 0, 1, .16), ('G5', .08, .9, .22)], .4),
    'fail.wav':       seq([('C5', 0, 1, .14), ('C5', .12, .8, .2)], .42),
    'mail.wav':       seq([('G6', 0, 1, .16), ('E6', .08, .85, .22)], .4),
    'reminder.wav':   seq([('C6', 0, 1, .16), ('E6', .1, .85, .16), ('C6', .2, .7, .22)], .55),
    'im.wav':         seq([('E6', 0, 1, .12), ('G6', .06, .85, .16)], .3),
    'uac.wav':        seq([('C6', 0, .8, .24), ('G6', 0, .5, .24)], .45),
}


def main(out):
    os.makedirs(out, exist_ok=True)
    for name, data in SOUNDS.items():
        pcm = (np.clip(data, -1, 1) * 32767).astype('<i2')
        with wave.open(os.path.join(out, name), 'wb') as w:
            w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes(pcm.tobytes())
        print('wrote', name, f'{len(data) / SR:.2f}s')


if __name__ == '__main__':
    main(sys.argv[1])
