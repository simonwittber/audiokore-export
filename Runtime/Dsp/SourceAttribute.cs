namespace Dffrnt.AudioKore.Dsp
{
    // Marks a SampleSource field on an instrument root: the root's driver bakes the matching
    // settings clip into it (the clip field named after the source field, clipA for sourceA).
    [System.AttributeUsage(System.AttributeTargets.Field, AllowMultiple = false)]
    public class SourceAttribute : System.Attribute
    {
    }
}
