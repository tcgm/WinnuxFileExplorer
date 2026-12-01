FROM mcr.microsoft.com/dotnet/sdk:8.0
RUN apt-get update && apt-get install -y --no-install-recommends \
      xvfb xauth x11-utils xdotool procps imagemagick libice6 libsm6 libfontconfig1 libx11-6 libxrandr2 libxi6 libxcursor1 \
      xdg-utils trash-cli file poppler-utils plocate shared-mime-info hicolor-icon-theme adwaita-icon-theme \
    && rm -rf /var/lib/apt/lists/*
