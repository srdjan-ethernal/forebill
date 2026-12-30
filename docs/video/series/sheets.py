"""Puts the sheets of several films on one picture: python sheets.py <work folder> <name> <ids>"""
import sys,subprocess,imageio_ffmpeg
W,n,*ids=sys.argv[1:]; f=''.join(f'[{i}]scale=1500:-1[v{i}];' for i in range(len(ids)))+''.join(f'[v{i}]' for i in range(len(ids)))+f'vstack=inputs={len(ids)}'
subprocess.run([imageio_ffmpeg.get_ffmpeg_exe(),'-y','-loglevel','error',*sum([['-i',f'{W}/sheets/{i}.jpg'] for i in ids],[]),'-filter_complex',f,'-frames:v','1',f'{W}/sheets/_{n}.jpg'],check=True)
