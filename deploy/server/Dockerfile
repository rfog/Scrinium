# scrinium-server in a container. NOT TESTED yet (no Docker on the machine it was written on): build it from the repository root with
#   docker build -f deploy/server/Dockerfile -t scrinium-server .
# and run it with a volume for the data folder and the folders of the bases (read-only is enough to search; the Inbox and the jobs write to the data folder):
#   docker run -d --name scrinium -p 8787:8787 -v scrinium-data:/data -v /ruta/de/tus/documentos:/bases:ro scrinium-server
# machine.json (in /data) needs «Web.Lan»: true so the server listens on the container's address, and «PublishedIndexes» / «Bases» pointing at /bases.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Scrinium.Server -c Release --self-contained false -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0
# The tools the jobs use: Tesseract (OCR, Spanish, English, French) and poppler (PDF pages for the OCR), ffmpeg (transcription). Calibre (ePub) is big: add it if wanted.
RUN apt-get update \
 && apt-get install -y --no-install-recommends tesseract-ocr tesseract-ocr-spa tesseract-ocr-eng tesseract-ocr-fra poppler-utils ffmpeg ca-certificates \
 && rm -rf /var/lib/apt/lists/*
COPY --from=build /out /opt/scrinium-server
RUN useradd --system --create-home --home-dir /data scrinium && mkdir -p /bases && chown scrinium /data
USER scrinium
ENV SCRINIUM_SERVER_DATA=/data
VOLUME /data
EXPOSE 8787
ENTRYPOINT ["/opt/scrinium-server/scrinium-server"]
CMD ["run"]
