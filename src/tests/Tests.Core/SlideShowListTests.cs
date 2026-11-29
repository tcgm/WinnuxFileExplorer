using FileSurfer.Core.Models;

namespace Tests.Core;

public class SlideShowListTests
{
    private static readonly string[] Folder = ["a.jpg", "b.png", "c.jpg", "d.gif"];

    [Fact]
    public void Several_selected_pictures_play_on_their_own()
    {
        SlideShowList show = SlideShowList.Create(Folder, ["c.jpg", "a.jpg"])!;
        Assert.Equal(["c.jpg", "a.jpg"], show.Pictures);
        Assert.Equal("c.jpg", show.Current);
    }

    [Fact]
    public void One_selected_picture_plays_the_folder_from_there()
    {
        SlideShowList show = SlideShowList.Create(Folder, ["c.jpg"])!;
        Assert.Equal(Folder, show.Pictures);
        Assert.Equal("c.jpg", show.Current);
        show.Next();
        Assert.Equal("d.gif", show.Current);
        show.Next();
        Assert.Equal("a.jpg", show.Current); // loops by default
        show.Back();
        Assert.Equal("d.gif", show.Current);
    }

    [Fact]
    public void Nothing_to_show_gives_null() => Assert.Null(SlideShowList.Create([], []));

    [Fact]
    public void Without_loop_the_ends_stop()
    {
        SlideShowList show = SlideShowList.Create(Folder, ["d.gif"])!;
        show.Loop = false;
        Assert.False(show.Next());
        Assert.Equal("d.gif", show.Current);
        SlideShowList first = SlideShowList.Create(Folder, [])!;
        first.Loop = false;
        Assert.False(first.Back());
    }

    [Fact]
    public void Shuffle_keeps_the_current_picture_and_every_picture()
    {
        SlideShowList show = SlideShowList.Create(Folder, ["b.png"])!;
        show.Shuffle(true, new Random(1));
        Assert.Equal("b.png", show.Current);
        Assert.Equal(Folder.Order(), show.Pictures.Order());
        show.Next();
        show.Shuffle(false);
        Assert.Equal(Folder, show.Pictures);
        Assert.Equal(show.Pictures[show.Index], show.Current);
    }
}
