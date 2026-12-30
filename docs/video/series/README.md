# One film for each feature

31 films of 22 to 41 seconds. The amounts on screen come from the program itself, run on `samples/`. `films.py` holds the spoken lines and what each one shows, `posts.py` the text of the posts and their times.

1. `python capture.py <work folder>` runs every command. The question film needs a local model on port 8080
2. `python pictures.py <work folder>` takes pictures of the pages. The website must run on port 5420
3. `python say.py <work folder> <part> 2`, in two parts, speaks the lines with Kokoro (needs `kokoro-onnx` and its two files in the folder named by `KOKORO`)
4. `python make.py <work folder> sheet` draws a sheet for each film to look at, and `python make.py <work folder> film <part> 3` records them in three parts
5. `python check.py <work folder>` checks length, sound and size
6. `python posts.py <work folder>`, then `python page.py <work folder> <page folder>` makes a page for reading everything before it goes out

The bill in the film about learning is invented, and the film says so. The commits in the film about history are made by `capture.py`.

Posted on LinkedIn (company page Forebill) and YouTube (@forebilldev) from 30 December 2026: the main film first, then one film a day at 15:00 Belgrade time until 30 January 2027. AI Defender posts at 9:00 and 21:00, Millbeam at 12:00 and 17:00. To change or delete one before it goes out: on LinkedIn Page posts, View all scheduled posts; on YouTube Studio, Content. `linkedin.js` and `youtube.js` are the helpers that fill in the posts. The finished films, covers and captions are in ~/Videos/Forebill-series.
