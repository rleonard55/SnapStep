"""Move public voice metadata and MP3 audio between SnapStep and edge-tts."""
import asyncio
import json
import re
import sys

import edge_tts

VOICE = re.compile(r"[a-zA-Z0-9-]{1,100}Neural", re.ASCII)


async def main(request):
    if request["operation"] == "list":
        voices = await edge_tts.list_voices()
        result = [
            {
                "Id": v["ShortName"], "Lang": v["Locale"],
                "Name": v.get("FriendlyName") or v["ShortName"],
            }
            for v in voices
            if VOICE.fullmatch(v["ShortName"])
        ]
        sys.stdout.buffer.write(json.dumps(result, ensure_ascii=False).encode("utf-8"))
        return
    if request["operation"] != "speak":
        raise ValueError("Invalid operation")
    text, voice, rate = request["text"], request["voice"], request["rate"]
    if not isinstance(text, str) or not 1 <= len(text) <= 900:
        raise ValueError("Invalid text length")
    if not VOICE.fullmatch(voice) or not isinstance(rate, int) or not -50 <= rate <= 100:
        raise ValueError("Invalid voice selection")
    speech = edge_tts.Communicate(text, voice, rate=f"{rate:+d}%",
                                  connect_timeout=8, receive_timeout=15)
    async for chunk in speech.stream():
        if chunk["type"] == "audio":
            sys.stdout.buffer.write(chunk["data"])


try:
    request = json.loads(sys.stdin.buffer.read(8192))
    asyncio.run(main(request))
except Exception:
    # Raw provider errors can contain request details. Send only the exit status.
    sys.exit(1)
