namespace VulkanStory.Game;

internal sealed partial class GameGraphicsAdapter
{
    internal (int Program, int Location) SetAimPromptFadeOffset(float x, float y)
    {
        int program = StatedProgram;
        var renderer = RequireDevice();
        int location = program == 0 ? -1 : renderer.GetUniformLocation(program, "transparentCenterOffset");
        if (location >= 0) renderer.SetUniform(program, location, x, y);
        return (program, location);
    }

    internal void ResetAimPromptFadeOffset((int Program, int Location) binding)
    {
        if (binding.Location >= 0) RequireDevice().SetUniform(binding.Program, binding.Location, 0f, 0f);
    }
}
